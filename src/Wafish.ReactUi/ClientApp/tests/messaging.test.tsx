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
import { MessagingPage } from "@/pages/messaging";

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

it("scopes writes to the selected website and retains the list draft on failure", async () => {
  let fail = true;
  const writes: string[] = [];
  vi.stubGlobal(
    "fetch",
    vi.fn(async (url: string, init: RequestInit) => {
      if (init.method === "POST") {
        writes.push(url);
        return new Response(
          JSON.stringify(fail ? { message: "Write denied" } : {}),
          { status: fail ? 403 : 200 },
        );
      }
      return new Response(
        JSON.stringify(url.endsWith("/websites") ? ["alpha", "beta"] : []),
      );
    }),
  );
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  render(
    <QueryClientProvider client={client}>
      <LocaleProvider>
        <MessagingPage />
      </LocaleProvider>
    </QueryClientProvider>,
  );
  await screen.findByRole("option", { name: "beta" });
  fireEvent.change(screen.getByLabelText("Website"), {
    target: { value: "beta" },
  });
  fireEvent.click(await screen.findByRole("button", { name: "Lists" }));
  fireEvent.change(screen.getByLabelText("List name"), {
    target: { value: "news" },
  });
  fireEvent.change(screen.getByLabelText("Display title"), {
    target: { value: "Newsletter" },
  });
  fireEvent.click(screen.getByRole("button", { name: "Save list" }));
  await screen.findByRole("alert");
  expect(screen.getByLabelText("List name")).toHaveValue("news");
  fail = false;
  fireEvent.click(screen.getByRole("button", { name: "Save list" }));
  await waitFor(() => expect(writes).toHaveLength(2));
  expect(writes.every((url) => url.endsWith("/api/messaging/beta/lists"))).toBe(
    true,
  );
});

it("previews templates, schedules campaigns, configures transport, and inspects delivery review", async () => {
  const calls: {
    url: string;
    method: string;
    body: Record<string, unknown>;
  }[] = [];
  vi.stubGlobal(
    "fetch",
    vi.fn(async (url: string, init: RequestInit) => {
      const method = init.method ?? "GET";
      if (method !== "GET") {
        calls.push({
          url,
          method,
          body: JSON.parse(String(init.body || "{}")),
        });
        return new Response(JSON.stringify({ operation: "saved" }));
      }
      const rows = url.includes("/records/campaigns")
        ? [{ id: "campaign", cancelled: 0 }]
        : url.includes("/records/deliveries")
          ? [{ id: "letter", state: "uncertain" }]
          : [];
      return new Response(
        JSON.stringify(url.endsWith("/websites") ? ["alpha"] : rows),
      );
    }),
  );
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  render(
    <QueryClientProvider client={client}>
      <LocaleProvider>
        <MessagingPage />
      </LocaleProvider>
    </QueryClientProvider>,
  );
  async function section(name: string) {
    fireEvent.click(await screen.findByRole("button", { name }));
  }
  function fill(name: string, value: string) {
    fireEvent.change(screen.getByLabelText(name), { target: { value } });
  }
  async function press(name: string, path: string) {
    fireEvent.click(screen.getByRole("button", { name }));
    await waitFor(() => expect(calls.at(-1)?.url).toContain(path));
    await waitFor(() =>
      expect(screen.getByRole("button", { name })).toBeEnabled(),
    );
  }
  await section("Providers");
  fill("SMTP host", "localhost");
  fill("Sender address", "a@example.test");
  fill("Sender name", "A");
  await press("Save provider", "providers/Transactional");
  await section("Templates");
  fill("Template name", "news");
  fill("Subject", "News");
  fill("Plain text", "Hello");
  await press("Publish version", "/templates");
  await press("Preview published version", "/preview");
  fill("Test recipient", "a@example.test");
  await press("Send test", "/test");
  await section("Contacts");
  fill("Email address", "a@example.test");
  fill("List names (comma separated)", "news");
  fill("Permission evidence", "test");
  await press("Import contact", "/contacts");
  await section("Campaigns");
  fill("Campaign title", "News");
  fill("List names (comma separated)", "news");
  fill("Template name", "news");
  fill("Send at (local time)", "2027-01-01T10:00");
  await press("Schedule campaign", "/campaigns");
  await press("Cancel pending", "/campaigns/campaign/cancel");
  await section("Deliveries");
  fill("Uncertain delivery ID", "letter");
  fill("Journal attempt ID", "attempt");
  fill("Independent evidence", "receipt");
  await press("Record decision", "deliveries/letter/resolve");
  await section("Suppression");
  fill("Email address", "a@example.test");
  fill("Report evidence", "Verified bounce");
  await press("Suppress destination", "/suppression");
});
