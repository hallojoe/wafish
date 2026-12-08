import { useEffect, useState, type FormEvent } from "react";
import { Link } from "react-router";
import { api } from "@/api/client";
import { useApi } from "@/hooks/api";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { ErrorNotice, Panel, QueryState } from "@/components/workspace";

export type TemplateChoice = { name: string; locale: string; version: number };
type Content = { subject: string; text: string; html?: string | null };
type Source = { content: Content; variables: string[] };
export type Overview = {
  sender: string | null;
  mailpit: string | null;
  uncertain: number;
  recent: {
    id: string;
    recipient: string;
    template: string;
    state: string;
    created: number;
  }[];
};

function deliveryLink(website: string, id: string) {
  return (
    "?" +
    new URLSearchParams({
      website,
      section: "deliveries",
      delivery: id,
    }).toString()
  );
}

function InboxLink({ url }: { url: string | null }) {
  return url ? (
    <a
      className="underline underline-offset-4"
      href={url}
      target="_blank"
      rel="noreferrer"
    >
      Open Mailpit
    </a>
  ) : null;
}

export function MessagingOverview({
  overview,
  website,
  onTest,
  onConfigure,
  onReview,
}: {
  overview: Overview;
  website: string;
  onTest: () => void;
  onConfigure: () => void;
  onReview: () => void;
}) {
  return (
    <div className="grid gap-4">
      <Panel
        title="Transactional sender"
        actions={
          <Button onClick={overview.sender ? onTest : onConfigure}>
            {overview.sender ? "Send test email" : "Configure sender"}
          </Button>
        }
      >
        <p>
          {overview.sender ||
            "Configure an SMTP sender to send your first test email."}
        </p>
        <InboxLink url={overview.mailpit} />
      </Panel>
      {overview.uncertain > 0 && (
        <Panel
          title="Needs review"
          actions={
            <Button variant="outline" onClick={onReview}>
              Review uncertain deliveries
            </Button>
          }
        >
          <p>
            {overview.uncertain}{" "}
            {overview.uncertain === 1 ? "delivery has" : "deliveries have"} an
            uncertain SMTP outcome.
          </p>
        </Panel>
      )}
      <Panel title="Recent deliveries">
        {overview.recent.length === 0 ? (
          <p>No email has been queued for this website.</p>
        ) : (
          <ul className="divide-y">
            {overview.recent.map((row) => (
              <li
                key={row.id}
                className="flex flex-wrap items-center justify-between gap-2 py-2"
              >
                <div>
                  <Link
                    className="font-medium underline underline-offset-4"
                    to={deliveryLink(website, row.id)}
                  >
                    {row.template}
                  </Link>
                  <div className="text-sm text-muted-foreground">
                    {row.recipient}
                  </div>
                </div>
                <div className="text-right">
                  <div className="capitalize">{row.state}</div>
                  <time className="text-xs text-muted-foreground">
                    {new Date(row.created * 1000).toLocaleString()}
                  </time>
                </div>
              </li>
            ))}
          </ul>
        )}
      </Panel>
    </div>
  );
}

export function DeliveryStatus({ base, id }: { base: string; id: string }) {
  const receipt = useApi<{ id: string; state: string }>(
    base + "deliveries/" + encodeURIComponent(id),
    true,
    5000,
  );
  return (
    <Panel title="Delivery status">
      <QueryState query={receipt}>
        {receipt.data && (
          <dl className="grid gap-1">
            <dt>Delivery ID</dt>
            <dd className="font-mono">{receipt.data.id}</dd>
            <dt>Status</dt>
            <dd className="capitalize">{receipt.data.state}</dd>
          </dl>
        )}
      </QueryState>
    </Panel>
  );
}

export function TestEmail({
  base,
  website,
  overview,
  initial,
  onPublish,
  onConfigure,
}: {
  base: string;
  website: string;
  overview: Overview;
  initial?: TemplateChoice;
  onPublish: () => void;
  onConfigure: () => void;
}) {
  const [offset, setOffset] = useState(0);
  const list = useApi<TemplateChoice[]>(
    base + "records/templates?offset=" + offset,
  );
  const rows = list.data ?? [];
  const first = (offset === 0 ? initial : undefined) ?? rows[0];
  return (
    <Panel title="Send test email">
      <QueryState query={list}>
        {!overview.sender ? (
          <Button onClick={onConfigure}>Configure sender</Button>
        ) : first ? (
          <TemplateSelector
            key={offset}
            rows={rows}
            initial={first}
            base={base}
            website={website}
            overview={overview}
          />
        ) : offset === 0 ? (
          <Button onClick={onPublish}>Publish a template</Button>
        ) : (
          <p>No more templates.</p>
        )}
        {(offset > 0 || rows.length === 100) && (
          <div className="flex gap-2 mt-4">
            <Button
              variant="outline"
              disabled={!offset}
              onClick={() => {
                setOffset(offset - 100);
              }}
            >
              Previous templates
            </Button>
            <Button
              variant="outline"
              disabled={rows.length < 100}
              onClick={() => {
                setOffset(offset + 100);
              }}
            >
              Next templates
            </Button>
          </div>
        )}
      </QueryState>
    </Panel>
  );
}

function TemplateSelector({
  rows,
  initial,
  base,
  website,
  overview,
}: {
  rows: TemplateChoice[];
  initial: TemplateChoice;
  base: string;
  website: string;
  overview: Overview;
}) {
  const [template, setSelected] = useState(initial);
  const choices = rows.some((row) => sameTemplate(row, template))
    ? rows
    : [template, ...rows];
  return (
    <>
      <label className="grid gap-1">
        Published template
        <select
          className="native-select"
          value={choices.findIndex((row) => sameTemplate(row, template))}
          onChange={(event) => setSelected(choices[Number(event.target.value)])}
        >
          {choices.map((row, index) => (
            <option
              value={index}
              key={JSON.stringify([row.name, row.locale, row.version])}
            >
              {row.name} · {row.locale} · v{row.version}
            </option>
          ))}
        </select>
      </label>
      <TemplateTest
        key={JSON.stringify([template.name, template.locale, template.version])}
        base={base}
        website={website}
        overview={overview}
        template={template}
      />
    </>
  );
}

function sameTemplate(a: TemplateChoice, b: TemplateChoice) {
  return a.name === b.name && a.locale === b.locale && a.version === b.version;
}

function TemplateTest({
  base,
  website,
  overview,
  template,
}: {
  base: string;
  website: string;
  overview: Overview;
  template: TemplateChoice;
}) {
  const source = useApi<Source>(
    base +
      "templates/" +
      encodeURIComponent(template.name) +
      "/" +
      encodeURIComponent(template.locale) +
      "/" +
      template.version,
  );
  return (
    <QueryState query={source}>
      {source.data && (
        <Composer
          base={base}
          website={website}
          overview={overview}
          template={template}
          source={source.data}
        />
      )}
    </QueryState>
  );
}

function Composer({
  base,
  website,
  overview,
  template,
  source,
}: {
  base: string;
  website: string;
  overview: Overview;
  template: TemplateChoice;
  source: Source;
}) {
  const [variables, setVariables] = useState<Record<string, string>>(() =>
    Object.fromEntries(source.variables.map((name) => [name, ""])),
  );
  const [recipient, setRecipient] = useState("");
  const [preview, setPreview] = useState<{
    body: string;
    content: Content;
  } | null>(null);
  const [previewError, setPreviewError] = useState<{
    body: string;
    error: unknown;
  } | null>(null);
  const [sendError, setSendError] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const [delivery, setDelivery] = useState("");
  const body = JSON.stringify({ ...template, variables });
  const ready = source.variables.every(
    (name) => variables[name]?.trim().length > 0,
  );
  useEffect(() => {
    if (!ready) return;
    const controller = new AbortController();
    const timer = setTimeout(async () => {
      try {
        const rendered = await api<{ content: Content }>(base + "preview", {
          method: "POST",
          body,
          signal: controller.signal,
        });
        if (!controller.signal.aborted) {
          setPreview({ body, content: rendered.content });
          setPreviewError(null);
        }
      } catch (error) {
        if (!controller.signal.aborted) setPreviewError({ body, error });
      }
    }, 200);
    return () => {
      clearTimeout(timer);
      controller.abort();
    };
  }, [base, body, ready]);
  const rendered = ready && preview?.body === body ? preview.content : null;
  async function send(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!rendered || busy) return;
    setBusy(true);
    setSendError(undefined);
    try {
      const id = await api<string>(base + "test", {
        method: "POST",
        body: JSON.stringify({ ...template, variables, recipient }),
      });
      setDelivery(id);
    } catch (error) {
      setSendError(error);
    } finally {
      setBusy(false);
    }
  }
  if (delivery)
    return (
      <div className="mt-4 grid gap-2">
        <p role="status">Test queued for {recipient}.</p>
        <div className="flex gap-4">
          <Link
            className="underline underline-offset-4"
            to={deliveryLink(website, delivery)}
          >
            View delivery
          </Link>
          <InboxLink url={overview.mailpit} />
        </div>
        <Button
          className="justify-self-start"
          variant="outline"
          onClick={() => setDelivery("")}
        >
          Send another test
        </Button>
      </div>
    );
  const content = rendered ?? source.content;
  return (
    <div className="mt-5 grid items-start gap-6 lg:grid-cols-2">
      <form className="grid gap-3" onSubmit={send}>
        <fieldset className="grid gap-3" disabled={busy}>
          {source.variables.map((name) => (
            <label key={name}>
              {(name[0].toUpperCase() + name.slice(1))
                .replace(/([a-z])([A-Z])/g, "$1 $2")
                .replace(/_/g, " ")}
              <Input
                required
                value={variables[name]}
                onChange={(event) =>
                  setVariables({ ...variables, [name]: event.target.value })
                }
              />
            </label>
          ))}
          <label>
            Test recipient
            <Input
              type="email"
              required
              value={recipient}
              onChange={(event) => setRecipient(event.target.value)}
            />
          </label>
          <Button disabled={!rendered || !recipient || busy}>
            {busy ? "Queuing test…" : "Send test"}
          </Button>
        </fieldset>
        {sendError != null && <ErrorNotice error={sendError} />}
      </form>
      <section
        aria-label="Email preview"
        className="min-w-0 rounded-lg border p-4"
      >
        <h3 className="mb-3 font-semibold">
          {rendered ? "Email preview" : "Published template"}
        </h3>
        <p className="text-sm text-muted-foreground">From {overview.sender}</p>
        <p className="my-2 font-semibold">{content.subject}</p>
        <p className="whitespace-pre-wrap break-words">{content.text}</p>
        {content.html && (
          <iframe
            title="HTML email preview"
            sandbox=""
            referrerPolicy="no-referrer"
            className="mt-4 w-full border bg-white"
            srcDoc={
              "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'\">" +
              content.html
            }
          />
        )}
        {ready && previewError?.body === body && (
          <ErrorNotice error={previewError.error} />
        )}
      </section>
    </div>
  );
}
