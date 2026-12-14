import { afterEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { LocaleProvider } from "@/locales/i18n";
import { NativeIngressPage, NativeApplicationSelectionPanel } from "@/pages/native-ingress";

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const status = { provider: "Traefik", phaseName: "Observed", desiredRevision: 3, lastObservedRevision: 3, updatedAt: "2026-01-01T00:00:00Z" };
const preview = { revision: 12, routes: [{ id: "site", host: "site.dev.localhost", destinations: ["http://127.0.0.1:8080/"] }] };

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={client}><LocaleProvider><NativeIngressPage /></LocaleProvider></QueryClientProvider>);
}

it("displays provider and approved hosts and only deploys the reviewed snapshot after confirmation", async () => {
  const writes: string[] = [];
  vi.stubGlobal("fetch", vi.fn(async (url: string, init: RequestInit) => {
    if (init.method === "POST") {
      writes.push(url);
      return Response.json(status);
    }
    return Response.json(url.endsWith("/status") ? status : preview);
  }));
  show();
  await screen.findByText("Traefik");
  await screen.findByText("site.dev.localhost");
  expect(writes).toEqual([]);
  fireEvent.click(screen.getByRole("button", { name: "Review synchronization" }));
  expect(screen.getByText("Synchronize gateway snapshot 12?")).toBeVisible();
  fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
  expect(writes).toEqual([]);
  fireEvent.click(screen.getByRole("button", { name: "Review synchronization" }));
  fireEvent.click(screen.getByRole("button", { name: "Synchronize", exact: true }));
  await screen.findByText(/Provider configuration was observed/);
  expect(writes).toEqual(["/wafish/api/ingress/synchronize/12"]);
});

it("reports conflicts, refreshes the preview and requires a new explicit review", async () => {
  let revision = 12;
  let writes = 0;
  vi.stubGlobal("fetch", vi.fn(async (url: string, init: RequestInit) => {
    if (init.method === "POST") {
      writes++;
      revision = 13;
      return Response.json({ outcome: "SnapshotConflict" }, { status: 409 });
    }
    return Response.json(url.endsWith("/status") ? status : { ...preview, revision });
  }));
  show();
  await screen.findByText("site.dev.localhost");
  fireEvent.click(screen.getByRole("button", { name: "Review synchronization" }));
  fireEvent.click(screen.getByRole("button", { name: "Synchronize", exact: true }));
  await screen.findByText("Synchronization not confirmed");
  await screen.findByText("Gateway snapshot revision: 13");
  await waitFor(() => expect(screen.getByRole("button", { name: "Review synchronization" })).toBeEnabled());
  expect(writes).toBe(1);
  expect(screen.queryByRole("button", { name: "Synchronize", exact: true })).toBeNull();
});

it("explains empty configuration and does not permit deployment when status cannot be loaded", async () => {
  vi.stubGlobal("fetch", vi.fn(async (url: string) =>
    url.endsWith("/status") ? Response.json({}, { status: 503 }) : Response.json({ revision: 12, routes: [] }),
  ));
  show();
  await screen.findByText("No approved active hostnames. Synchronization would remove managed routes.");
  await screen.findByText("Unable to load data");
  expect(screen.getByRole("button", { name: "Review synchronization" })).toBeDisabled();
});

it("stages a catalog selection without deploying and retains the reserved application", async () => {
  const application = { id: "direct", host: "direct.dev.localhost", destinations: ["http://127.0.0.1:8082/"] };
  let revision = 0;
  let enabledIds: string[] = [];
  const writes: unknown[] = [];
  const onSaved = vi.fn(async () => {});
  vi.stubGlobal("fetch", vi.fn(async (url: string, init: RequestInit) => {
    if (init.method === "PUT") {
      const body = JSON.parse(String(init.body));
      writes.push({ url, body });
      revision++;
      enabledIds = body.enabledIds;
    }
    return Response.json({ revision, applications: [application], enabledIds });
  }));
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={client}><LocaleProvider>
    <NativeApplicationSelectionPanel disabled={false} onSaved={onSaved} />
  </LocaleProvider></QueryClientProvider>);
  await screen.findByText("direct.dev.localhost");
  const checkbox = screen.getByRole("checkbox");
  expect(checkbox).not.toBeChecked();
  fireEvent.click(checkbox);
  fireEvent.click(screen.getByRole("button", { name: "Save desired selection" }));
  await screen.findByText(/Desired selection saved/);
  expect(writes).toEqual([{ url: "/wafish/api/ingress/applications", body: { expectedRevision: 0, enabledIds: ["direct"] } }]);
  expect(onSaved).toHaveBeenCalledOnce();
});
