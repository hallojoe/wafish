import {
  cleanup,
  fireEvent,
  render,
  screen,
  waitFor,
} from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, expect, it, vi } from "vitest";
import { FleetDeploymentsPage } from "@/pages/fleet-deployments";
import { FleetPage } from "@/pages/fleet";

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});
function show(page: React.ReactNode) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  render(<QueryClientProvider client={client}>{page}</QueryClientProvider>);
}
const inventory = {
  revision: 4,
  groups: [
    {
      id: "prod",
      revision: 2,
      revisions: [
        { revision: 1, configuration: { routes: ["older"] } },
        { revision: 2, configuration: { routes: ["newer"] } },
      ],
    },
  ],
  gateways: [
    {
      id: "east",
      group: "prod",
      certificates: ["A".repeat(64)],
      revoked: false,
    },
  ],
};
it("reviews rollback as a new publication and retains a conflicting draft", async () => {
  let body;
  vi.stubGlobal(
    "fetch",
    vi.fn(async (url: string, init: RequestInit) => {
      if (init.method === "POST") {
        body = JSON.parse(String(init.body));
        return Response.json({ message: "Revision conflict" }, { status: 409 });
      }
      return Response.json(url.endsWith("/audit") ? [] : inventory);
    }),
  );
  show(<FleetDeploymentsPage />);
  await screen.findByText("prod");
  fireEvent.change(screen.getByLabelText("Select deployment group"), {
    target: { value: "prod" },
  });
  fireEvent.click(screen.getByText("Edit group"));
  fireEvent.change(screen.getByLabelText("Load retained revision"), {
    target: { value: "1" },
  });
  fireEvent.click(screen.getByLabelText("east"));
  fireEvent.click(screen.getByText("Review new revision"));
  expect(body).toBeUndefined();
  fireEvent.click(screen.getByText("Confirm publish"));
  await screen.findByText("Revision conflict");
  expect(body).toEqual({
    expectedRevision: 4,
    group: "prod",
    targets: ["east"],
    configuration: { routes: ["older"] },
  });
  fireEvent.click(screen.getByText("Back to draft"));
  expect(screen.getByLabelText("Configuration to publish")).toHaveValue(
    JSON.stringify({ routes: ["older"] }, null, 2),
  );
});
it("shows reported gateway revisions and obtains an operator-bound snapshot", async () => {
  const fetcher = vi.fn(async (url: string) => {
    if (url.endsWith("/status"))
      return Response.json({
        gateways: [
          {
            ...inventory.gateways[0],
            connected: true,
            active: 1,
            desired: 2,
            downloaded: 2,
            outcome: "rejected",
          },
        ],
        groups: [{ id: "prod", partial: true }],
      });
    if (url.endsWith("/inspections"))
      return Response.json({ status: "pending", id: "ticket" });
    return Response.json({ status: "complete", result: { ready: true } });
  });
  vi.stubGlobal("fetch", fetcher);
  show(<FleetPage />);
  await screen.findByText("Partial rollout in prod");
  fireEvent.click(screen.getByText("east"));
  fireEvent.click(screen.getByText("Request snapshot"));
  await waitFor(() => expect(screen.getByText("complete")).toBeVisible());
});

it("reviews enrollment rotation and rollout targets before submitting changes", async () => {
  const writes: { path: string; body: Record<string, unknown> }[] = [];
  vi.stubGlobal(
    "fetch",
    vi.fn(async (path: string, init: RequestInit) => {
      if (init.method === "POST")
        writes.push({ path, body: JSON.parse(String(init.body)) });
      return Response.json(path.endsWith("/audit") ? [] : inventory);
    }),
  );
  show(<FleetDeploymentsPage />);
  await screen.findByText("prod");
  fireEvent.click(screen.getByText("Manage enrollment"));
  fireEvent.change(screen.getByLabelText("Existing enrollment"), {
    target: { value: "east" },
  });
  fireEvent.change(
    screen.getByLabelText("Certificate SHA-256 fingerprints, one per line"),
    {
      target: { value: "A".repeat(64) + "\n" + "B".repeat(64) },
    },
  );
  fireEvent.click(screen.getByText("Review enrollment"));
  expect(writes).toHaveLength(0);
  fireEvent.click(screen.getByText("Confirm enroll"));
  await screen.findByText(/Controller accepted/);
  expect(writes[0].body).toMatchObject({
    id: "east",
    expectedRevision: 4,
    revoked: false,
    certificates: ["A".repeat(64), "B".repeat(64)],
  });
  fireEvent.change(screen.getByLabelText("Select deployment group"), {
    target: { value: "prod" },
  });
  fireEvent.click(screen.getByText("Edit group"));
  expect(screen.getByText("Review rollout of revision 2")).toBeDisabled();
  fireEvent.click(screen.getByLabelText("east"));
  fireEvent.click(screen.getByText("Review rollout of revision 2"));
  fireEvent.click(screen.getByText("Confirm rollout"));
  await waitFor(() =>
    expect(writes[1].body).toEqual({
      expectedRevision: 4,
      group: "prod",
      targets: ["east"],
      revision: 2,
    }),
  );
});
