import { useState } from "react";
import { api, config } from "@/api/client";
import { useApi } from "@/hooks/api";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import {
  ErrorNotice,
  PageTitle,
  Panel,
  QueryState,
} from "@/components/workspace";

type Source = { name: string; profile: string; prefix: string };
type State = {
  hostSources: Source[];
  draft: Source[];
  active: Source[];
  profiles: string[];
  revision: number;
  activeRevision: number | null;
  publishedRevision?: number;
  published?: Source[];
  controllerRevision?: number;
  allowManagedSources: boolean;
  gateways?: {
    id: string;
    desired: number;
    downloaded: number;
    active: number;
    outcome: string;
  }[];
};

export function MediaSourcesPage() {
  const [scope, setScope] = useState(config.controller ? "" : "local");
  return (
    <>
      <PageTitle title="Media sources" />
      {config.controller && (
        <label>
          Deployment group
          <Input value={scope} onChange={(e) => setScope(e.target.value)} />
        </label>
      )}
      {scope && <MediaSourceWorkspace key={scope} scope={scope} />}
    </>
  );
}

export function MediaSourceWorkspace({ scope }: { scope: string }) {
  const path = "api/media-sources/" + encodeURIComponent(scope);
  const query = useApi(path);
  const state = query.data as State | undefined;
  const [edit, setEdit] = useState<{ revision: number; sources: Source[] }>();
  const [targets, setTargets] = useState("");
  const [error, setError] = useState<unknown>();
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState(false);
  const sources = edit?.sources ?? state?.draft ?? [];
  function change(next: Source[]) {
    setEdit({ revision: edit?.revision ?? state!.revision, sources: next });
    setNotice("");
  }
  function update(index: number, values: Partial<Source>) {
    change(sources.map((s, i) => (i === index ? { ...s, ...values } : s)));
  }
  async function write(action: "draft" | "validate" | "activate") {
    setBusy(true);
    setError(undefined);
    setNotice("");
    try {
      const body =
        action === "activate"
          ? {
              expectedRevision: state!.revision,
              expectedControllerRevision: state!.controllerRevision ?? 0,
              targets: targets
                .split(",")
                .map((t) => t.trim())
                .filter(Boolean),
            }
          : { expectedRevision: edit?.revision ?? state!.revision, sources };
      await api(path + "/" + action, {
        method: "POST",
        body: JSON.stringify(body),
      });
      if (action === "draft") setEdit(undefined);
      await query.refetch();
      setNotice(
        action === "validate"
          ? "Validation passed."
          : action === "draft"
            ? "Draft saved."
            : "Activation submitted.",
      );
    } catch (failure) {
      setError(failure);
    } finally {
      setBusy(false);
    }
  }
  return (
    <QueryState query={query}>
      {state && (
        <>
          <Panel title="Host sources">
            <ul>
              {state.hostSources.map((s) => (
                <li key={s.name}>
                  {s.name} · {s.profile} · {s.prefix || "/"} (read-only)
                </li>
              ))}
            </ul>
          </Panel>
          <Panel title="Managed sources">
            <p>
              {config.controller ? `Published revision ${state.publishedRevision ?? 0}` : `Active revision ${state.activeRevision}`}. Saved revision {state.revision}.
            </p>
            {(config.controller ? state.published ?? [] : state.active).map((s) => (
              <p key={s.name}>
                {s.name} · {s.profile} · {s.prefix || "/"}
              </p>
            ))}
            {state.allowManagedSources && (
              <fieldset disabled={busy}>
                <legend>Draft sources</legend>
                {sources.map((s, i) => (
                  <div className="grid gap-2 sm:grid-cols-4" key={i}>
                    <label>
                      Name
                      <Input
                        value={s.name}
                        onChange={(e) => update(i, { name: e.target.value })}
                      />
                    </label>
                    <label>
                      Profile
                      <select
                        className="native-select"
                        value={s.profile}
                        onChange={(e) => update(i, { profile: e.target.value })}
                      >
                        {state.profiles.map((p) => (
                          <option key={p}>{p}</option>
                        ))}
                      </select>
                    </label>
                    <label>
                      Object prefix
                      <Input
                        value={s.prefix}
                        onChange={(e) => update(i, { prefix: e.target.value })}
                      />
                    </label>
                    <Button
                      variant="outline"
                      onClick={() => change(sources.filter((_, j) => j !== i))}
                    >
                      Remove source
                    </Button>
                  </div>
                ))}
                <Button
                  disabled={!state.profiles.length}
                  onClick={() =>
                    change([
                      ...sources,
                      { name: "", profile: state.profiles[0], prefix: "" },
                    ])
                  }
                >
                  Add source
                </Button>
                {config.controller && (
                  <label>
                    Rollout targets (comma separated)
                    <Input
                      value={targets}
                      onChange={(e) => setTargets(e.target.value)}
                    />
                  </label>
                )}
                <div className="flex gap-2">
                  <Button disabled={!edit} onClick={() => void write("draft")}>
                    Save draft
                  </Button>
                  <Button
                    variant="outline"
                    onClick={() => void write("validate")}
                  >
                    Validate draft
                  </Button>
                  <Button
                    disabled={
                      !!edit ||
                      !state.revision ||
                      (config.controller && !targets.trim())
                    }
                    onClick={() => void write("activate")}
                  >
                    Activate saved draft
                  </Button>
                  {edit && (
                    <Button
                      variant="outline"
                      onClick={() => setEdit(undefined)}
                    >
                      Discard edits
                    </Button>
                  )}
                </div>
              </fieldset>
            )}
            {!state.allowManagedSources && (
              <p>The host controls these sources.</p>
            )}
            <ErrorNotice error={error} />
            <p role="status">{notice}</p>
            {state.gateways?.map((g) => (
              <p key={g.id}>
                {g.id} · Desired {g.desired} · Downloaded {g.downloaded} ·
                Active {g.active} · {g.outcome}
              </p>
            ))}
          </Panel>
        </>
      )}
    </QueryState>
  );
}
