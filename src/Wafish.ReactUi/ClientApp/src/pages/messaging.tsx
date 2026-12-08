import { useState, type FormEvent } from "react";
import { useSearchParams } from "react-router";
import {
  MessagingOverview,
  TestEmail,
  DeliveryStatus,
  type TemplateChoice,
  type Overview,
} from "./messaging-test-email";
import { api } from "@/api/client";
import { useApi } from "@/hooks/api";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import {
  ErrorNotice,
  JsonView,
  PageTitle,
  Panel,
  QueryState,
} from "@/components/workspace";

const sections = [
  "queue",
  "providers",
  "templates",
  "lists",
  "contacts",
  "campaigns",
  "deliveries",
  "consent",
  "suppression",
] as const;
type Section = (typeof sections)[number];
type Row = Record<string, string | number | null>;
const title = (name: string) => name[0].toUpperCase() + name.slice(1);

export function MessagingPage() {
  const websites = useApi<string[]>("api/messaging/websites");
  const [params, setParams] = useSearchParams();
  const selected = params.get("website") ?? "";
  const site = websites.data?.includes(selected)
    ? selected
    : websites.data?.[0];
  return (
    <>
      <PageTitle title="Messaging" />
      <QueryState query={websites}>
        <label>
          Website
          <select
            className="native-select"
            value={site ?? ""}
            onChange={(event) => setParams({ website: event.target.value })}
          >
            {websites.data?.map((name) => (
              <option key={name}>{name}</option>
            ))}
          </select>
        </label>
        {site ? (
          <MessagingWorkspace key={site} website={site} />
        ) : (
          <p>No messaging websites are available.</p>
        )}
      </QueryState>
    </>
  );
}

export function MessagingWorkspace({ website }: { website: string }) {
  const [params, setParams] = useSearchParams();
  const requested = params.get("section");
  const section =
    requested === "test" || sections.includes(requested as Section)
      ? requested
      : "overview";
  const navigate = (next: string, extra: Record<string, string> = {}) =>
    setParams({ website, section: next, ...extra });
  const base = "api/messaging/" + encodeURIComponent(website) + "/";
  const overview = useApi<Overview>(
    base + "overview",
    section === "overview" || section === "test",
    section === "overview" ? 5000 : false,
  );
  const choice =
    params.get("name") &&
    params.get("locale") &&
    Number(params.get("version")) > 0
      ? {
          name: params.get("name")!,
          locale: params.get("locale")!,
          version: Number(params.get("version")),
        }
      : undefined;
  const openTest = (template?: TemplateChoice) =>
    navigate(
      "test",
      template
        ? {
            name: template.name,
            locale: template.locale,
            version: String(template.version),
          }
        : {},
    );
  return (
    <div className="space-y-4">
      <nav
        aria-label="Messaging sections"
        className="flex gap-1 overflow-x-auto border-b pb-1"
      >
        {(["overview", ...sections] as const).map((name) => (
          <Button
            key={name}
            variant="ghost"
            size="sm"
            className={
              section === name || (section === "test" && name === "templates")
                ? "bg-muted font-semibold"
                : "text-muted-foreground"
            }
            aria-pressed={
              section === name || (section === "test" && name === "templates")
            }
            onClick={() => navigate(name)}
          >
            {title(name)}
          </Button>
        ))}
      </nav>
      {section === "overview" ? (
        <QueryState query={overview}>
          {overview.data && (
            <MessagingOverview
              overview={overview.data}
              website={website}
              onTest={() => openTest()}
              onConfigure={() => navigate("providers")}
              onReview={() => navigate("deliveries", { state: "uncertain" })}
            />
          )}
        </QueryState>
      ) : section === "test" ? (
        <QueryState query={overview}>
          {overview.data && (
            <TestEmail
              base={base}
              website={website}
              overview={overview.data}
              initial={choice}
              onPublish={() => navigate("templates")}
              onConfigure={() => navigate("providers")}
            />
          )}
        </QueryState>
      ) : section === "deliveries" && params.get("delivery") ? (
        <DeliveryStatus base={base} id={params.get("delivery")!} />
      ) : (
        <MessagingSection
          key={section + (params.get("state") ?? "")}
          website={website}
          section={section as Section}
          onTest={openTest}
          uncertain={
            section === "deliveries" && params.get("state") === "uncertain"
          }
        />
      )}
    </div>
  );
}

function MessagingSection({
  website,
  section,
  onTest,
  uncertain,
}: {
  website: string;
  section: Section;
  onTest: (template: TemplateChoice) => void;
  uncertain: boolean;
}) {
  const base = "api/messaging/" + encodeURIComponent(website) + "/";
  const [offset, setOffset] = useState(0);
  const records = useApi<Row[]>(
    base +
      "records/" +
      (uncertain ? "uncertain" : section) +
      "?offset=" +
      offset,
    true,
    ["queue", "deliveries", "campaigns"].includes(section) ? 5000 : false,
  );
  const [notice, setNotice] = useState("");
  const [error, setError] = useState<unknown>();
  const [result, setResult] = useState<unknown>();
  const [busy, setBusy] = useState(false);

  async function send(path: string, method: string, body?: unknown) {
    setError(undefined);
    setResult(undefined);
    setNotice("");
    setBusy(true);
    try {
      const response = await api(base + path, {
        method,
        body: body === undefined ? undefined : JSON.stringify(body),
      });
      setResult(response);
      setNotice(method === "GET" ? "" : "Saved.");
      await records.refetch();
    } catch (failure) {
      setError(failure);
    } finally {
      setBusy(false);
    }
  }

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const get = (name: string) => String(data.get(name) ?? "");
    const lists = get("lists")
      .split(",")
      .map((value) => value.trim())
      .filter(Boolean);
    try {
      if (section === "providers") {
        void send("providers/" + get("purpose"), "PUT", {
          host: get("host"),
          port: Number(get("port")),
          security: get("security"),
          fromAddress: get("sender"),
          fromName: get("senderName"),
          username: get("username") || null,
          credential: get("credential") || null,
          dkimSelector: get("selector") || null,
          dkimCredential: get("key") || null,
        });
      } else if (section === "templates") {
        const name = get("name"),
          locale = get("locale");
        void send("templates", "POST", {
          name,
          locale,
          content: {
            subject: get("subject"),
            text: get("text"),
            html: get("html") || null,
          },
        });
      } else if (section === "lists") {
        void send("lists", "POST", {
          name: get("name"),
          title: get("title"),
          public: data.has("public"),
        });
      } else if (section === "contacts") {
        void send("contacts", "POST", {
          email: get("email"),
          lists,
          evidence: get("evidence"),
        });
      } else if (section === "campaigns") {
        void send("campaigns", "POST", {
          title: get("title"),
          lists,
          template: get("template"),
          locale: get("locale"),
          variables: JSON.parse(get("variables") || "{}"),
          due: new Date(get("due")).toISOString(),
        });
      } else if (section === "suppression") {
        void send("suppression", "POST", {
          email: get("email"),
          reason: get("reason"),
          evidence: get("evidence"),
        });
      } else if (section === "deliveries") {
        void send(
          "deliveries/" + encodeURIComponent(get("delivery")) + "/resolve",
          "POST",
          {
            attempt: get("attempt"),
            accepted: get("decision") === "Confirmed acceptance",
            evidence: get("evidence"),
          },
        );
      }
    } catch (failure) {
      setError(failure);
    }
  }

  const rows = records.data ?? [];
  const columns = Object.keys(rows[0] ?? {});
  const input = (
    label: string,
    name: string,
    value = "",
    type = "text",
    required = true,
  ) => (
    <label key={name}>
      {label}
      <Input name={name} type={type} defaultValue={value} required={required} />
    </label>
  );
  const select = (label: string, name: string, values: string[]) => (
    <label>
      {label}
      <select name={name} className="native-select">
        {values.map((item) => (
          <option key={item}>{item}</option>
        ))}
      </select>
    </label>
  );
  const area = (label: string, name: string, value = "") => (
    <label>
      {label}
      <Textarea name={name} defaultValue={value} />
    </label>
  );
  return (
    <Panel title={uncertain ? "Uncertain deliveries" : title(section)}>
      <QueryState query={records}>
        {rows.length ? (
          <div className="overflow-auto">
            <table className="w-full text-left text-sm">
              <thead>
                <tr>
                  {columns.map((col) => (
                    <th key={col} scope="col" className="p-2">
                      {title(col)}
                    </th>
                  ))}
                  {["campaigns", "deliveries"].includes(section) && (
                    <th>Actions</th>
                  )}
                </tr>
              </thead>
              <tbody>
                {rows.map((row, index) => (
                  <tr key={String(row.id ?? row.name ?? index)}>
                    {columns.map((col) => (
                      <td className="p-2" key={col}>
                        {section === "templates" && col === "name" ? (
                          <button
                            className="font-medium underline underline-offset-4"
                            onClick={() =>
                              onTest({
                                name: String(row.name),
                                locale: String(row.locale),
                                version: Number(row.version),
                              })
                            }
                          >
                            {String(row.name)}
                          </button>
                        ) : (
                          String(row[col] ?? "")
                        )}
                      </td>
                    ))}
                    {section === "campaigns" && (
                      <td>
                        <Button
                          disabled={busy}
                          onClick={() =>
                            void send("campaigns/" + row.id, "GET")
                          }
                        >
                          Progress
                        </Button>
                        {!row.cancelled && (
                          <Button
                            disabled={busy}
                            variant="outline"
                            onClick={() =>
                              void send(
                                "campaigns/" + row.id + "/cancel",
                                "POST",
                              )
                            }
                          >
                            Cancel pending
                          </Button>
                        )}
                      </td>
                    )}
                    {section === "deliveries" && (
                      <td>
                        {row.state === "uncertain" && (
                          <Button
                            onClick={() =>
                              void send(
                                "deliveries/" + row.id + "/attempt",
                                "GET",
                              )
                            }
                          >
                            Inspect attempt
                          </Button>
                        )}
                      </td>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : (
          <p>No records.</p>
        )}
        {(offset > 0 || rows.length === 100) && (
          <div>
            <Button disabled={!offset} onClick={() => setOffset(offset - 100)}>
              Previous
            </Button>
            <Button
              disabled={rows.length < 100}
              onClick={() => setOffset(offset + 100)}
            >
              Next
            </Button>
          </div>
        )}
      </QueryState>
      <form className="mt-4 grid max-w-2xl gap-3" onSubmit={submit}>
        {section === "providers" && (
          <>
            {select("Purpose", "purpose", ["Transactional", "Subscription"])}
            {input("SMTP host", "host")}
            {input("Port", "port", "587", "number")}
            {select("Transport security", "security", [
              "StartTls",
              "Tls",
              "Loopback",
            ])}
            {input("Sender address", "sender", "", "email")}
            {input("Sender name", "senderName")}
            {input("SMTP username", "username", "", "text", false)}
            {input("Credential reference", "credential", "", "text", false)}
            {input("DKIM selector", "selector", "", "text", false)}
            {input("DKIM key reference", "key", "", "text", false)}
            <Button disabled={busy}>Save provider</Button>
          </>
        )}
        {section === "templates" && (
          <>
            {input("Template name", "name")}
            {input("Locale", "locale", "en")}
            {input("Subject", "subject", "", "text", false)}
            {area("Plain text", "text")}
            {area("HTML", "html")}
            <Button disabled={busy}>Publish version</Button>
          </>
        )}
        {section === "lists" && (
          <>
            {input("List name", "name")}
            {input("Display title", "title")}
            <label>
              <input type="checkbox" name="public" defaultChecked /> Public
              signup
            </label>
            <Button disabled={busy}>Save list</Button>
          </>
        )}
        {section === "contacts" && (
          <>
            {input("Email address", "email", "", "email")}
            {input("List names (comma separated)", "lists")}
            {input("Permission evidence", "evidence")}
            <Button disabled={busy}>Import contact</Button>
          </>
        )}
        {section === "campaigns" && (
          <>
            {input("Campaign title", "title")}
            {input("List names (comma separated)", "lists")}
            {input("Template name", "template")}
            {input("Locale", "locale", "en")}
            {area("Variables (JSON)", "variables", "{}")}
            {input("Send at (local time)", "due", "", "datetime-local")}
            <Button disabled={busy}>Schedule campaign</Button>
          </>
        )}
        {section === "suppression" && (
          <>
            {input("Email address", "email", "", "email")}
            {select("Reason", "reason", ["bounce", "complaint", "blocked"])}
            {input("Report evidence", "evidence")}
            <Button disabled={busy}>Suppress destination</Button>
          </>
        )}
        {section === "deliveries" && (
          <>
            {input("Uncertain delivery ID", "delivery")}
            {input("Journal attempt ID", "attempt")}
            {select("Verified outcome", "decision", [
              "Confirmed acceptance",
              "Confirmed non-acceptance",
            ])}
            {input("Independent evidence", "evidence")}
            <Button disabled={busy}>Record decision</Button>
          </>
        )}
      </form>
      {error != null && <ErrorNotice error={error} />}
      {notice && <p role="status">{notice}</p>}
      {result != null && <JsonView value={result} />}
    </Panel>
  );
}
