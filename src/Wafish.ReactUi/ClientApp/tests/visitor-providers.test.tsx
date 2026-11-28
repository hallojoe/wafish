import { afterEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { LocaleProvider } from "@/locales/i18n";
import { config } from "@/api/client";
import { ProviderWorkspace, VisitorProvidersPage } from "@/pages/visitor-providers";
afterEach(() => { cleanup(); vi.unstubAllGlobals(); config.controller = false; });
function setup(revision = 1) {
  let current = revision;
  let fail = false;
  const requests: { url: string; body: Record<string, unknown> }[] = [];
  const sites = [{ id: "website", origin: "https://site.test", providers: [{ id: "github", type: "GitHub", clientIdReference: "Client", clientSecretReference: "Secret" }] }];
  vi.stubGlobal("fetch", vi.fn(async (url: string, options: RequestInit) => {
    if (options.method && options.method !== "GET") {
      requests.push({ url, body: JSON.parse(String(options.body)) });
      if (fail) return new Response(JSON.stringify({ message: "Draft conflict" }), { status: 409 });
      current++;
      return new Response("{}", { status: 200 });
    }
    return new Response(JSON.stringify({ profiles: { revision: current, draft: current === 0 ? [] : sites }, activeRevision: 1, activeGeneration: "generation-one", controllerRevision: 7, gateways: [{ id: "gateway-one", desired: 2, active: 1 }] }));
  }));
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={client}><LocaleProvider>{config.controller ? <VisitorProvidersPage /> : <ProviderWorkspace scope="local" />}</LocaleProvider></QueryClientProvider>);
  return { requests, failure: (value: boolean) => { fail = value; } };
}
it("imports explicitly and retains failed edits while disabling activation", async () => {
  const fixture = setup(0);
  await screen.findByText(/Persisted revision: 0/);
  fireEvent.click(screen.getByRole("button", { name: "Import startup profiles" }));
  await screen.findByText(/Persisted revision: 1/);
  const input = screen.getByLabelText("Provider profiles");
  fireEvent.change(input, { target: { value: "invalid" } });
  fireEvent.click(screen.getByRole("button", { name: "Validate draft" }));
  await screen.findByRole("alert");
  expect(input).toHaveValue("invalid");
  expect(screen.getByRole("button", { name: "Activate saved draft" })).toBeDisabled();
  fireEvent.click(screen.getByRole("button", { name: "Discard draft" }));
  fireEvent.click(screen.getByRole("button", { name: "Disable github" }));
  expect((input as HTMLTextAreaElement).value).toContain('"enabled": false');
  fixture.failure(true);
  fireEvent.click(screen.getByRole("button", { name: "Save draft" }));
  await screen.findByText("Draft conflict");
  expect((input as HTMLTextAreaElement).value).toContain('"enabled": false');
  fixture.failure(false);
  fireEvent.click(screen.getByRole("button", { name: "Enable github" }));
  fireEvent.click(screen.getByRole("button", { name: "Delete github" }));
  fireEvent.click(screen.getByRole("button", { name: "Save draft" }));
  await screen.findByText(/Persisted revision: 2/);
  expect(fixture.requests.at(-1)?.body.expectedRevision).toBe(1);
  expect(JSON.stringify(fixture.requests.at(-1)?.body.sites)).not.toContain("github");
  fireEvent.click(screen.getByRole("button", { name: "Add provider to website" }));
  expect((input as HTMLTextAreaElement).value).toContain("github-1");
  fireEvent.click(screen.getByRole("button", { name: "Discard draft" }));
  fireEvent.click(screen.getByRole("button", { name: "Validate draft" }));
  await screen.findByText("Validation passed.");
  fireEvent.click(screen.getByRole("button", { name: "Activate saved draft" }));
  await waitFor(() => expect(fixture.requests.at(-1)?.url).toContain("/activate"));
});
it("shows controller observations and sends explicit rollout targets", async () => {
  config.controller = true;
  const fixture = setup();
  await screen.findByLabelText("Provider profiles");
  fireEvent.change(screen.getByLabelText("Deployment group"), { target: { value: "production" } });
  await screen.findByLabelText("Rollout targets (comma separated)");
  fireEvent.change(screen.getByLabelText("Rollout targets (comma separated)"), { target: { value: "gateway-one, gateway-two" } });
  fireEvent.click(screen.getByRole("button", { name: "Activate saved draft" }));
  await waitFor(() => expect(fixture.requests.at(-1)?.body).toMatchObject({ expectedRevision: 1, expectedControllerRevision: 7, targets: ["gateway-one", "gateway-two"] }));
  expect(fixture.requests.at(-1)?.url).toContain("production/activate");
});
