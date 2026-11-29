import { afterEach, expect, it, vi } from "vitest";
import {
  cleanup,
  fireEvent,
  render,
  screen,
  waitFor,
} from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { LocaleProvider } from "@/locales/i18n";
import { config } from "@/api/client";
import { MediaSourceWorkspace } from "@/pages/media-sources";
import { MediaBindingEditor } from "@/components/media-binding-editor";

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  config.controller = false;
});
function show(element: React.ReactNode) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  render(
    <QueryClientProvider client={client}>
      <LocaleProvider>{element}</LocaleProvider>
    </QueryClientProvider>,
  );
}
it("keeps host sources read-only and preserves a conflicting draft", async () => {
  const state = {
    hostSources: [{ name: "catalog", profile: "azure", prefix: "" }],
    profiles: ["azure"],
    draft: [],
    active: [],
    revision: 1,
    activeRevision: 0,
    allowManagedSources: true,
  };
  const fetcher = vi.fn(async (_url: string, options: RequestInit) =>
    options.method === "POST"
      ? new Response(JSON.stringify({ message: "Draft conflict" }), {
          status: 409,
        })
      : new Response(JSON.stringify(state)),
  );
  vi.stubGlobal("fetch", fetcher);
  show(<MediaSourceWorkspace scope="local" />);
  await screen.findByText(/catalog.*read-only/);
  fireEvent.click(screen.getByText("Add source"));
  fireEvent.change(screen.getByLabelText("Name"), {
    target: { value: "photos" },
  });
  fireEvent.click(screen.getByText("Save draft"));
  await screen.findByText("Draft conflict");
  expect(screen.getByLabelText("Name")).toHaveValue("photos");
  expect(screen.getByText("Activate saved draft")).toBeDisabled();
  fireEvent.click(screen.getByText("Discard edits"));
  expect(screen.queryByLabelText("Name")).toBeNull();
});
it("uses the saved controller revision and explicit rollout targets", async () => {
  config.controller = true;
  const writes: unknown[] = [];
  vi.stubGlobal(
    "fetch",
    vi.fn(async (_url: string, options: RequestInit) => {
      if (options.method === "POST")
        writes.push(JSON.parse(String(options.body)));
      return new Response(
        JSON.stringify({
          hostSources: [],
          profiles: ["aws"],
          draft: [],
          active: [],
          revision: 3,
          activeRevision: 2,
          controllerRevision: 7,
          allowManagedSources: true,
        }),
      );
    }),
  );
  show(<MediaSourceWorkspace scope="production" />);
  await screen.findByText("Activate saved draft");
  expect(screen.getByText("Activate saved draft")).toBeDisabled();
  fireEvent.change(screen.getByLabelText("Rollout targets (comma separated)"), {
    target: { value: "one, two" },
  });
  fireEvent.click(screen.getByText("Activate saved draft"));
  await waitFor(() =>
    expect(writes).toEqual([
      {
        expectedRevision: 3,
        expectedControllerRevision: 7,
        targets: ["one", "two"],
      },
    ]),
  );
});
it("selects active names and explains signed redirect access", async () => {
  vi.stubGlobal(
    "fetch",
    vi.fn(async () => new Response('["assets","photos"]')),
  );
  const onChange = vi.fn();
  show(
    <MediaBindingEditor
      value='{"source":"assets","delivery":"redirect"}'
      onChange={onChange}
    />,
  );
  await screen.findByText(/Anyone holding the link/);
  fireEvent.change(screen.getByLabelText("Source"), {
    target: { value: "photos" },
  });
  expect(JSON.parse(onChange.mock.calls[0][0])).toEqual({
    source: "photos",
    delivery: "redirect",
  });
});

it("shows host sources without mutation controls when management is disabled", async () => {
  vi.stubGlobal("fetch", vi.fn(async () => new Response(JSON.stringify({
    hostSources: [{ name: "product-images", profile: "azure", prefix: "images" }],
    profiles: ["azure"], draft: [], active: [], revision: 0, activeRevision: 0, allowManagedSources: false,
  }))));
  show(<MediaSourceWorkspace scope="local" />);
  await screen.findByText(/product-images.*read-only/);
  expect(screen.getByText("The host controls these sources.")).toBeVisible();
  expect(screen.queryByText("Add source")).toBeNull();
});
