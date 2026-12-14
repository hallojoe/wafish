import { useRef, useState } from "react";
import { api } from "@/api/client";
import { useApi } from "@/hooks/api";
import { Button } from "@/components/ui/button";
import { ErrorNotice, PageTitle, Panel, QueryState } from "@/components/workspace";

type Status = {
  provider: string;
  desiredRevision: number | null;
  lastObservedRevision: number | null;
  phaseName: string;
  updatedAt: string;
};

type Preview = {
  revision: number;
  routes: { id: string; host: string; destinations: string[]; executionMode?: number | string }[];
};

const root = "api/ingress";
const revisionLabel = (revision: number | null | undefined) =>
  revision == null ? "Not recorded" : String(revision);

export function NativeIngressPage() {
  const status = useApi<Status>(root + "/status");
  const preview = useApi<Preview>(root + "/preview");
  const [selected, setSelected] = useState<Preview>();
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState("");
  const [failure, setFailure] = useState<unknown>();
  const lock = useRef(false);

  const available = !status.error && !preview.error && !status.isFetching &&
    !preview.isFetching && !!status.data && !!preview.data &&
    Number.isSafeInteger(preview.data.revision) && preview.data.revision > 0;
  const changed = selected !== undefined && (
    !preview.data || JSON.stringify(selected) !== JSON.stringify(preview.data)
  );

  async function refresh() {
    setSelected(undefined);
    setNotice("");
    setFailure(undefined);
    await Promise.all([status.refetch(), preview.refetch()]);
  }

  async function synchronize() {
    if (lock.current || !selected || changed || !available) return;
    lock.current = true;
    setBusy(true);
    setFailure(undefined);
    setNotice("");
    try {
      await api(root + "/synchronize/" + selected.revision, { method: "POST" });
      setNotice("Provider configuration was observed. This does not verify application or certificate health.");
    } catch (error) {
      setFailure(error);
    } finally {
      // A failed request may have changed the provider. Require review, never retry blindly.
      setSelected(undefined);
      await Promise.all([status.refetch(), preview.refetch()]);
      lock.current = false;
      setBusy(false);
    }
  }

  return (
    <>
      <PageTitle title="Native ingress" subtitle="Inspect and explicitly synchronize the host-managed native ingress provider.">
        <Button variant="outline" disabled={busy || status.isFetching || preview.isFetching} onClick={() => void refresh()}>
          Refresh
        </Button>
      </PageTitle>
      <div className="space-y-6">
        <Panel title="Deployment status">
          <QueryState query={status}>
            {status.data && (
              <>
                <dl className="details-grid">
                  <dt>Provider</dt><dd>{status.data.provider}</dd>
                  <dt>Phase</dt><dd>{status.data.phaseName}</dd>
                  <dt>Desired deployment revision</dt><dd>{revisionLabel(status.data.desiredRevision)}</dd>
                  <dt>Last observed deployment revision</dt><dd>{revisionLabel(status.data.lastObservedRevision)}</dd>
                  <dt>Last status update</dt><dd>{status.data.updatedAt}</dd>
                </dl>
                <p className="mt-4 text-sm text-muted-foreground">
                  Deployment revisions are independent of gateway snapshot revisions. Observations are historical, not continuous health checks.
                </p>
              </>
            )}
          </QueryState>
        </Panel>
        <Panel title="Desired hostname configuration">
          <QueryState query={preview}>
            {preview.data && (
              <div className="space-y-4">
                <p>Gateway snapshot revision: {revisionLabel(preview.data.revision)}</p>
                <p className="text-sm text-muted-foreground">
                  Inline hosts retain Wafish runtime policies. Separately owned native direct applications bypass all Wafish request-time policies. Provider settings are controlled by the host.
                </p>
                {preview.data.routes.length === 0 ? (
                  <p>No approved active hostnames. Synchronization would remove managed routes.</p>
                ) : (
                  <div className="table-scroll">
                    <table>
                      <thead><tr><th>Hostname</th><th>Execution</th><th>Destination</th></tr></thead>
                      <tbody>{preview.data.routes.map(route => (
                        <tr key={route.id}><td>{route.host}</td><td>{route.executionMode === 0 || route.executionMode === "NativeDirect" ? "Native direct (no Wafish policies)" : route.executionMode === 1 || route.executionMode === "WafishInline" ? "Wafish inline" : "Not reported"}</td><td>{route.destinations.join(", ")}</td></tr>
                      ))}</tbody>
                    </table>
                  </div>
                )}
                {!selected && (
                  <Button disabled={!available || busy} onClick={() => {
                    setNotice("");
                    setFailure(undefined);
                    setSelected(preview.data);
                  }}>Review synchronization</Button>
                )}
                {selected && (
                  <section aria-label="Confirm synchronization" className="space-y-3 rounded-md border p-4">
                    <h3 className="font-semibold">Synchronize gateway snapshot {selected.revision}?</h3>
                    <p>This changes the dedicated native provider configuration, including removing managed hostnames no longer in the preview.</p>
                    {changed && <p role="alert">The preview changed. Cancel and review the new configuration.</p>}
                    <div className="flex flex-wrap gap-2">
                      <Button disabled={busy || changed || !available} onClick={() => void synchronize()}>Synchronize</Button>
                      <Button variant="outline" disabled={busy} onClick={() => setSelected(undefined)}>Cancel</Button>
                    </div>
                  </section>
                )}
              </div>
            )}
          </QueryState>
          <ErrorNotice error={failure} draft={false} title="Synchronization not confirmed" />
          <p role="status">{notice}</p>
        </Panel>
      </div>
    </>
  );
}
