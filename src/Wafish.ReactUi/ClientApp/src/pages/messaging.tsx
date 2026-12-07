import { useState, type FormEvent } from "react";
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
  const [selected, setSelected] = useState("");
  const site = selected || websites.data?.[0];
  return (
    <>
      <PageTitle title="Messaging" />
      <QueryState query={websites}>
        <label>
          Website
          <select
            className="native-select"
            value={site ?? ""}
            onChange={(event) => setSelected(event.target.value)}
          >
            {websites.data?.map((name) => (
              <option key={name}>{name}</option>
            ))}
          </select>
        </label>
        {site && <MessagingWorkspace key={site} website={site} />}
      </QueryState>
    </>
  );
}

export function MessagingWorkspace({ website }: { website: string }) {
  const [section, setSection] = useState<Section>("queue");
  return (
    <div className="space-y-4">
      <nav aria-label="Messaging sections" className="flex flex-wrap gap-2">
        {sections.map((name) => (
          <Button
            key={name}
            variant={section === name ? "default" : "outline"}
            aria-pressed={section === name}
            onClick={() => setSection(name)}
          >
            {title(name)}
          </Button>
        ))}
      </nav>
      <MessagingSection key={section} website={website} section={section} />
    </div>
  );
}

function MessagingSection({
  website,
  section,
}: {
  website: string;
  section: Section;
}) {
  const base = "api/messaging/" + encodeURIComponent(website) + "/";
  const [offset, setOffset] = useState(0);
  const records = useApi<Row[]>(
    base + "records/" + section + "?offset=" + offset,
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
    const action =
      (event.nativeEvent as SubmitEvent).submitter?.getAttribute("value") ?? "";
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
        if (action === "publish")
          void send("templates", "POST", {
            name,
            locale,
            content: {
              subject: get("subject"),
              text: get("text"),
              html: get("html") || null,
            },
          });
        else
          void send(action, "POST", {
            name,
            locale,
            variables: JSON.parse(get("variables") || "{}"),
            recipient: get("recipient"),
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
    <Panel title={title(section)}>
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
                        {String(row[col] ?? "")}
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
            {area("Variables (JSON)", "variables", "{}")}
            {input("Test recipient", "recipient", "", "email", false)}
            <div className="flex gap-2">
              <Button value="publish" disabled={busy}>
                Publish version
              </Button>
              <Button value="preview" disabled={busy}>
                Preview published version
              </Button>
              <Button value="test" disabled={busy}>
                Send test
              </Button>
            </div>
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
