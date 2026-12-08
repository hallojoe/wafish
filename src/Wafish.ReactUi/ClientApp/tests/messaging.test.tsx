import { afterEach, expect, it, vi } from "vitest";
import {
  act,
  cleanup,
  fireEvent,
  render,
  screen,
  waitFor,
} from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { LocaleProvider } from "@/locales/i18n";
import { MemoryRouter } from "react-router";
import { MessagingPage } from "@/pages/messaging";

const emptyOverview = { sender: null, recent: [], uncertain: 0, mailpit: null };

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
        JSON.stringify(
          url.endsWith("/websites")
            ? ["alpha", "beta"]
            : url.endsWith("/overview")
              ? emptyOverview
              : [],
        ),
      );
    }),
  );
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  render(
    <QueryClientProvider client={client}>
      <LocaleProvider>
        <MemoryRouter>
          <MessagingPage />
        </MemoryRouter>
      </LocaleProvider>
    </QueryClientProvider>,
  );
  await screen.findByRole("option", { name: "beta" });
  fireEvent.click(
    await screen.findByRole("button", { name: "Configure sender" }),
  );
  expect(await screen.findByLabelText("SMTP host")).toBeVisible();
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

it("publishes templates, schedules campaigns, configures transport, and inspects delivery review", async () => {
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
        JSON.stringify(
          url.endsWith("/websites")
            ? ["alpha"]
            : url.endsWith("/overview")
              ? emptyOverview
              : rows,
        ),
      );
    }),
  );
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  render(
    <QueryClientProvider client={client}>
      <LocaleProvider>
        <MemoryRouter>
          <MessagingPage />
        </MemoryRouter>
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

it("guides a test from the selected template to its website delivery receipt", async () => {
  const overview = {
    sender: "demo@example.test",
    mailpit: "http://localhost:8025/",
    uncertain: 1,
    recent: [
      {
        id: "before",
        recipient: "other@example.test",
        template: "Welcome",
        state: "uncertain",
        created: 1700000000,
      },
    ],
  };
  const template = { name: "booking.notification", locale: "en", version: 2 };
  const source = {
    content: {
      subject: "{{subject}}",
      text: "{{details}}",
      html: "<p>{{details}}</p>",
    },
    variables: ["subject", "details"],
  };
  const calls: { path: string; body: Record<string, unknown> }[] = [];
  let reject = true;
  let published = template;
  vi.stubGlobal(
    "fetch",
    vi.fn(async (path: string, init: RequestInit) => {
      let data: unknown = [];
      if (path.endsWith("/websites")) data = ["meetup"];
      else if (path.endsWith("/overview")) data = overview;
      else if (path.includes("/records/templates")) data = [published];
      else if (path.includes("/templates/booking.notification/en/"))
        data = source;
      else if (path.endsWith("/deliveries/receipt"))
        data = { id: "receipt", state: "accepted" };
      else if (init.method === "POST") {
        const body = JSON.parse(String(init.body));
        calls.push({ path, body });
        if (path.endsWith("/test") && reject)
          return new Response("{}", { status: 403 });
        data = path.endsWith("/test")
          ? "receipt"
          : {
              version: 2,
              content: {
                subject: body.variables.subject,
                text: body.variables.details,
                html: "<b>Preview</b>",
              },
            };
      }
      return new Response(JSON.stringify(data));
    }),
  );
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  render(
    <QueryClientProvider client={client}>
      <LocaleProvider>
        <MemoryRouter>
          <MessagingPage />
        </MemoryRouter>
      </LocaleProvider>
    </QueryClientProvider>,
  );
  await screen.findByText("demo@example.test");
  expect(screen.getByRole("link", { name: "Welcome" })).toHaveAttribute(
    "href",
    expect.stringContaining("delivery=before"),
  );
  fireEvent.click(screen.getByText("Review uncertain deliveries"));
  await screen.findByRole("heading", { name: "Uncertain deliveries" });
  fireEvent.click(screen.getByRole("button", { name: "Overview" }));
  fireEvent.click(await screen.findByText("Send test email"));
  await screen.findByText("booking.notification · en · v2");
  fireEvent.change(await screen.findByLabelText("Subject"), {
    target: { value: "A booking" },
  });
  fireEvent.change(screen.getByLabelText("Details"), {
    target: { value: "A confirmation" },
  });
  fireEvent.change(screen.getByLabelText("Test recipient"), {
    target: { value: "test@example.test" },
  });
  await screen.findByRole("heading", { name: "Email preview" });
  published = { ...template, version: 3 };
  act(() => {
    client.setQueriesData(
      {
        predicate: (query) =>
          String(query.queryKey[0]).includes("/records/templates"),
      },
      [published],
    );
  });
  expect(screen.getByLabelText("Published template")).toHaveDisplayValue(
    "booking.notification · en · v2",
  );
  expect(screen.getByLabelText("Subject")).toHaveValue("A booking");
  expect(screen.getByTitle("HTML email preview")).toHaveAttribute(
    "sandbox",
    "",
  );
  expect(screen.getByText("A confirmation")).toBeVisible();
  fireEvent.click(screen.getByText("Send test"));
  await screen.findByRole("alert");
  expect(screen.getByLabelText("Test recipient")).toHaveValue(
    "test@example.test",
  );
  reject = false;
  fireEvent.click(screen.getByText("Send test"));
  await screen.findByText("Test queued for test@example.test.");
  expect(calls.at(-1)?.body).toMatchObject({
    ...template,
    variables: { subject: "A booking", details: "A confirmation" },
  });
  expect(screen.getByText("Open Mailpit")).toHaveAttribute(
    "href",
    overview.mailpit,
  );
  fireEvent.click(screen.getByText("View delivery"));
  await screen.findByText("accepted");
  fireEvent.click(screen.getByRole("button", { name: "Templates" }));
  fireEvent.click(await screen.findByRole("button", { name: template.name }));
  expect(await screen.findByLabelText("Published template")).toHaveDisplayValue(
    "booking.notification · en · v3",
  );
});
