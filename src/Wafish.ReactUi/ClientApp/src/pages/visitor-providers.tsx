import { useState } from "react";
import { api, config, field, object, rows, text } from "@/api/client";
import { useApi } from "@/hooks/api";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import { PageTitle, Panel, QueryState, ErrorNotice, JsonView } from "@/components/workspace";

export function VisitorProvidersPage() {
  const [scope, setScope] = useState("local");
  return <><PageTitle title="Visitor providers" />
    {config.controller && <label>Deployment group<Input value={scope} onChange={e => setScope(e.target.value)} /></label>}
    <ProviderWorkspace key={scope} scope={scope} /></>;
}
export function ProviderWorkspace({ scope }: { scope: string }) {
  const path = `api/visitor-providers/${encodeURIComponent(scope)}`;
  const query = useApi(path);
  const profiles = object(field(query.data, "profiles"));
  const revision = field(profiles, "revision");
  const [draft, setDraft] = useState<string>();
  const [base, setBase] = useState<number>();
  const [targets, setTargets] = useState("");
  const [error, setError] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState("");
  const value = draft ?? JSON.stringify(field(profiles, "draft") ?? [], null, 2);
  async function write(action: "import" | "save" | "validate" | "activate") {
    setBusy(true); setError(undefined); setNotice("");
    try {
      const body = action === "save" || action === "validate"
        ? { expectedRevision: base ?? revision, sites: JSON.parse(value) }
        : { expectedRevision: revision, expectedControllerRevision: field(query.data, "controllerRevision") ?? 0,
            targets: targets.split(",").map(t => t.trim()).filter(Boolean) };
      await api(path + (action === "save" ? "" : `/${action}`), { method: action === "save" ? "PUT" : "POST", body: JSON.stringify(body) });
      if (action === "save" || action === "import") { setDraft(undefined); setBase(undefined); }
      setNotice(action === "validate" ? "Validation passed." : "Operation completed.");
      await query.refetch();
    } catch (failure) { setError(failure); } finally { setBusy(false); }
  }
  function edit(next: string) { setBase(base ?? Number(revision)); setDraft(next); }
  function changeProvider(siteIndex: number, providerIndex: number, remove: boolean) {
    try {
      const sites = JSON.parse(value);
      if (remove) sites[siteIndex].providers.splice(providerIndex, 1);
      else sites[siteIndex].providers[providerIndex].enabled = sites[siteIndex].providers[providerIndex].enabled === false;
      edit(JSON.stringify(sites, null, 2));
    } catch (failure) { setError(failure); }
  }
  function addProvider(siteIndex: number) {
    try {
      const sites = JSON.parse(value);
      let number = 1;
      while (sites[siteIndex].providers.some((p: { id: string }) => p.id === `github-${number}`)) number++;
      sites[siteIndex].providers.push({ id: `github-${number}`, type: "GitHub", clientIdReference: "Credentials:GitHub:ClientId", clientSecretReference: "Credentials:GitHub:ClientSecret" });
      edit(JSON.stringify(sites, null, 2));
    } catch (failure) { setError(failure); }
  }
  let sites: unknown[] = [];
  try { const parsed = JSON.parse(value); if (Array.isArray(parsed)) sites = parsed; } catch { /* Keep invalid drafts editable. */ }
  return <Panel title="Provider configuration"><QueryState query={query}>
    <p>Persisted revision: {text(revision)}. Active revision: {text(field(query.data, "activeRevision"))}.</p>
    <p>Active generation: {text(field(query.data, "activeGeneration"))}.</p>
    <p>Import startup profiles once. Save a draft, validate it, then activate it. Use credential references only.</p>
    <ErrorNotice error={error} /><p role="status">{notice}</p>
    <div className="flex gap-2"><Button disabled={busy || revision !== 0} onClick={() => void write("import")}>Import startup profiles</Button>
      <Button variant="outline" disabled={busy} onClick={() => { setDraft(undefined); setBase(undefined); }}>Discard draft</Button></div>
    <label>Provider profiles<Textarea className="min-h-72 font-mono" value={value} onChange={e => edit(e.target.value)} /></label>
    {sites.map((site, si) => <div key={si}>{text(field(site, "id"))}<Button variant="outline" disabled={busy} onClick={() => addProvider(si)}>Add provider to {text(field(site, "id"))}</Button>{rows(field(site, "providers")).map((provider, pi) => <div key={pi}>
      {text(field(provider, "id"))} <Button variant="outline" disabled={busy} onClick={() => changeProvider(si, pi, false)}>{field(provider, "enabled") === false ? "Enable" : "Disable"} {text(field(provider, "id"))}</Button>
      <Button variant="outline" disabled={busy} onClick={() => changeProvider(si, pi, true)}>Delete {text(field(provider, "id"))}</Button>
    </div>)}</div>)}
    {config.controller && <label>Rollout targets (comma separated)<Input value={targets} onChange={e => setTargets(e.target.value)} /></label>}
    <div className="flex gap-2"><Button disabled={busy || revision === 0} onClick={() => void write("save")}>Save draft</Button>
      <Button disabled={busy || revision === 0} onClick={() => void write("validate")}>Validate draft</Button>
      <Button disabled={busy || revision === 0 || draft !== undefined} onClick={() => void write("activate")}>Activate saved draft</Button></div>
    {config.controller && <JsonView value={field(query.data, "gateways")} />}
  </QueryState></Panel>;
}
