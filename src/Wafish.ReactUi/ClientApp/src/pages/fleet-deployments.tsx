import { useState } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { targetLabel, write } from "@/api/client";
import { useApi } from "@/hooks/api";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import {
  ErrorNotice,
  Field,
  JsonView,
  PageTitle,
  Panel,
} from "@/components/workspace";

interface Revision {
  revision: number;
  configuration: Record<string, unknown>;
}
interface Group {
  id: string;
  revision: number;
  revisions: Revision[];
}
interface Enrollment {
  id: string;
  group: string;
  certificates: string[];
  revoked: boolean;
}
interface Inventory {
  revision: number;
  groups: Group[];
  gateways: Enrollment[];
}
interface Change {
  action: "publish" | "rollout" | "enroll";
  body: Record<string, unknown>;
}

function editableConfiguration(configuration: Record<string, unknown>) {
  const editable = { ...configuration };
  delete editable.mediaSources;
  delete editable.visitorProviders;
  return JSON.stringify(editable, null, 2);
}

function ReviewChange({
  change,
  applied,
  cancel,
}: {
  change: Change;
  applied: () => void;
  cancel: () => void;
}) {
  const mutation = useMutation({
    mutationFn: () => write("api/fleet/" + change.action, "POST", change.body),
    onSuccess: applied,
  });
  return (
    <Panel title={"Review " + change.action + " on " + targetLabel()}>
      <JsonView value={change.body} />
      <ErrorNotice error={mutation.error} />
      <Button disabled={mutation.isPending} onClick={() => mutation.mutate()}>
        Confirm {change.action}
      </Button>
      <Button variant="outline" disabled={mutation.isPending} onClick={cancel}>
        Back to draft
      </Button>
    </Panel>
  );
}

function GroupEditor({
  fleet,
  group,
  done,
}: {
  fleet: Inventory;
  group: string;
  done: () => void;
}) {
  const current = fleet.groups.find((g) => g.id === group);
  const latest = current?.revisions.at(-1);
  const [base] = useState(fleet.revision);
  const [source, setSource] = useState(latest?.revision ?? 0);
  const [draft, setDraft] = useState(
    editableConfiguration(
      latest?.configuration ?? {
        protocol: 1,
        schema: 1,
        routes: [],
        clusters: [],
        bindings: [],
      },
    ),
  );
  const [targets, setTargets] = useState<string[]>([]);
  const [change, review] = useState<Change>();
  const [error, setError] = useState<unknown>();
  const candidates = fleet.gateways.filter(
    (g) => g.group === group && !g.revoked,
  );
  function publish() {
    try {
      const configuration: unknown = JSON.parse(draft);
      review({
        action: "publish",
        body: { expectedRevision: base, group, targets, configuration },
      });
      setError(undefined);
    } catch (e) {
      setError(e);
    }
  }
  if (change)
    return (
      <ReviewChange
        change={change}
        applied={done}
        cancel={() => review(undefined)}
      />
    );
  return (
    <Panel title={"Deployment group " + group}>
      <div className="grid gap-4">
        {current && (
          <Field label="Load retained revision">
            <select
              value={source}
              onChange={(e) => {
                const revision = current.revisions.find(
                  (r) => r.revision === Number(e.target.value),
                );
                if (revision) {
                  setSource(revision.revision);
                  setDraft(editableConfiguration(revision.configuration));
                }
              }}
            >
              {current.revisions.map((r) => (
                <option key={r.revision} value={r.revision}>
                  {r.revision}
                </option>
              ))}
            </select>
          </Field>
        )}
        <Field label="Configuration to publish">
          <Textarea
            rows={12}
            value={draft}
            onChange={(e) => setDraft(e.target.value)}
          />
        </Field>
        <fieldset>
          <legend>Target gateways</legend>
          {candidates.map((g) => (
            <label key={g.id} className="mr-4">
              <input
                type="checkbox"
                checked={targets.includes(g.id)}
                onChange={(e) =>
                  setTargets(
                    e.target.checked
                      ? [...targets, g.id]
                      : targets.filter((id) => id !== g.id),
                  )
                }
              />{" "}
              {g.id}
            </label>
          ))}
        </fieldset>
        <p>
          {targets.length
            ? "Only selected gateways receive this assignment."
            : "Publishing without targets creates an unassigned revision."}
        </p>
        <ErrorNotice error={error} />
        <div className="flex flex-wrap gap-2">
          <Button onClick={publish}>Review new revision</Button>
          <Button
            variant="outline"
            disabled={!latest || !targets.length}
            onClick={() =>
              review({
                action: "rollout",
                body: {
                  expectedRevision: base,
                  group,
                  revision: latest!.revision,
                  targets,
                },
              })
            }
          >
            Review rollout of revision {latest?.revision ?? "—"}
          </Button>
        </div>
      </div>
    </Panel>
  );
}

function EnrollmentEditor({
  fleet,
  done,
}: {
  fleet: Inventory;
  done: () => void;
}) {
  const [id, setId] = useState("");
  const [group, setGroup] = useState("");
  const [fingerprints, setFingerprints] = useState("");
  const [revoked, setRevoked] = useState(false);
  const [change, review] = useState<Change>();
  const [base] = useState(fleet.revision);
  if (change)
    return (
      <ReviewChange
        change={change}
        cancel={() => review(undefined)}
        applied={done}
      />
    );
  function select(value: string) {
    const g = fleet.gateways.find((g) => g.id === value);
    setId(g?.id ?? "");
    setGroup(g?.group ?? "");
    setRevoked(g?.revoked ?? false);
    setFingerprints(g?.certificates.join("\n") ?? "");
  }
  return (
    <Panel title="Gateway enrollment">
      <div className="grid gap-3">
        <Field label="Existing enrollment">
          <select defaultValue="" onChange={(e) => select(e.target.value)}>
            <option value="">New enrollment</option>
            {fleet.gateways.map((g) => (
              <option key={g.id}>{g.id}</option>
            ))}
          </select>
        </Field>
        <Field label="Gateway ID">
          <Input value={id} onChange={(e) => setId(e.target.value)} />
        </Field>
        <Field label="Deployment group">
          <Input value={group} onChange={(e) => setGroup(e.target.value)} />
        </Field>
        <Field label="Certificate SHA-256 fingerprints, one per line">
          <Textarea
            value={fingerprints}
            onChange={(e) => setFingerprints(e.target.value)}
          />
        </Field>
        <label>
          <input
            type="checkbox"
            checked={revoked}
            onChange={(e) => setRevoked(e.target.checked)}
          />{" "}
          Revoke gateway access
        </label>
        <Button
          disabled={!id || !group || !fingerprints.trim()}
          onClick={() =>
            review({
              action: "enroll",
              body: {
                expectedRevision: base,
                id,
                group,
                certificates: fingerprints.trim().split(/\s+/),
                revoked,
              },
            })
          }
        >
          Review enrollment
        </Button>
      </div>
    </Panel>
  );
}

export function FleetDeploymentsPage() {
  const query = useApi<Inventory>("api/fleet");
  const audit = useApi("api/fleet/audit");
  const client = useQueryClient();
  const [group, setGroup] = useState("");
  const [editor, setEditor] = useState<Inventory>();
  const [enroll, setEnroll] = useState(false);
  const [notice, setNotice] = useState("");
  function done() {
    setEditor(undefined);
    setNotice(
      "Controller accepted the change. Check gateway activation in Fleet.",
    );
    void client.invalidateQueries();
  }
  const groups = [
    ...new Set([
      ...(query.data?.groups.map((g) => g.id) ?? []),
      ...(query.data?.gateways.map((g) => g.group) ?? []),
    ]),
  ];
  return (
    <>
      <PageTitle title="Fleet deployments" />
      <ErrorNotice error={query.error} draft={false} />
      {notice && <p role="status">{notice}</p>}
      {editor ? (
        <>
          {enroll ? (
            <EnrollmentEditor fleet={editor} done={done} />
          ) : (
            <GroupEditor fleet={editor} group={group} done={done} />
          )}
          <Button
            variant="outline"
            onClick={() => {
              setEditor(undefined);
              void query.refetch();
            }}
          >
            Discard draft and reload
          </Button>
        </>
      ) : (
        <Panel title="Controller changes">
          <div className="grid gap-3">
            <Field label="Select deployment group">
              <select value={group} onChange={(e) => setGroup(e.target.value)}>
                <option value="">Select group</option>
                {groups.map((id) => (
                  <option key={id}>{id}</option>
                ))}
              </select>
            </Field>
            <div className="flex gap-2">
              <Button
                disabled={!group || !query.data || query.isFetching}
                onClick={() => {
                  setEnroll(false);
                  setEditor(query.data);
                  setNotice("");
                }}
              >
                Edit group
              </Button>
              <Button
                variant="outline"
                disabled={!query.data || query.isFetching}
                onClick={() => {
                  setEnroll(true);
                  setEditor(query.data);
                  setNotice("");
                }}
              >
                Manage enrollment
              </Button>
            </div>
          </div>
        </Panel>
      )}
      <Panel title="Controller audit">
        <ErrorNotice error={audit.error} draft={false} />
        {audit.data != null && <JsonView value={audit.data} />}
      </Panel>
    </>
  );
}
