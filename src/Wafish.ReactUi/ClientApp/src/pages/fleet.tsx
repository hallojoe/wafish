import { useState } from "react";
import { useMutation, useQuery } from "@tanstack/react-query";
import { api, write } from "@/api/client";
import { useApi } from "@/hooks/api";
import { Button } from "@/components/ui/button";
import {
  ErrorNotice,
  JsonView,
  PageTitle,
  Panel,
} from "@/components/workspace";

interface GatewayStatus {
  id: string;
  group: string;
  revoked: boolean;
  connected: boolean;
  seen: string | null;
  desired: number;
  downloaded: number;
  active: number;
  outcome: string;
}
interface Inspection {
  status: string;
  id?: string;
  result?: unknown;
}

function InspectGateway({ gateway }: { gateway: GatewayStatus }) {
  const path = "api/fleet/" + encodeURIComponent(gateway.id) + "/inspections";
  const start = useMutation({
    mutationFn: () => write<Inspection>(path, "POST", {}),
  });
  const id = start.data?.id;
  const current = useQuery({
    queryKey: [path, id],
    queryFn: ({ signal }) => api<Inspection>(path + "/" + id, { signal }),
    enabled: Boolean(id),
    refetchInterval: (query) =>
      query.state.data?.status === "pending" ? 2000 : false,
  });
  const state = current.data?.status ?? start.data?.status;
  return (
    <Panel title={"Inspect " + gateway.id}>
      <Button
        disabled={
          !gateway.connected ||
          gateway.revoked ||
          start.isPending ||
          state === "pending"
        }
        onClick={() => start.mutate()}
      >
        Request snapshot
      </Button>
      <ErrorNotice error={current.error ?? start.error} draft={false} />
      {state && <p role="status">{state}</p>}
      {current.data?.result != null && <JsonView value={current.data.result} />}
    </Panel>
  );
}

export function FleetPage() {
  const status = useApi<{
    gateways: GatewayStatus[];
    groups: { id: string; partial: boolean }[];
  }>("api/fleet/status", true, 5000);
  const [selected, select] = useState("");
  const gateway = status.data?.gateways.find((g) => g.id === selected);
  return (
    <>
      <PageTitle title="Gateway fleet" />
      <ErrorNotice error={status.error} draft={false} />
      <Panel title="Enrolled gateways">
        {status.isLoading && <p role="status">Loading gateways</p>}
        {status.data && !status.data.gateways.length && (
          <p>No enrolled gateways.</p>
        )}
        {status.data && status.data.gateways.length > 0 && (
          <div className="overflow-x-auto">
            <table className="w-full text-left">
              <thead>
                <tr>
                  {[
                    "Gateway",
                    "Group",
                    "Status",
                    "Last report",
                    "Desired",
                    "Downloaded",
                    "Active",
                    "Outcome",
                  ].map((column) => (
                    <th key={column}>{column}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {status.data.gateways.map((g) => (
                  <tr key={g.id}>
                    <td>
                      <button
                        className="underline"
                        onClick={() => select(g.id)}
                      >
                        {g.id}
                      </button>
                    </td>
                    <td>{g.group}</td>
                    <td>
                      {g.revoked
                        ? "Revoked"
                        : g.connected
                          ? "Connected"
                          : "Offline"}
                    </td>
                    <td>
                      {g.seen ? new Date(g.seen).toLocaleString() : "Never"}
                    </td>
                    <td>{g.desired}</td>
                    <td>{g.downloaded}</td>
                    <td>{g.active}</td>
                    <td>{g.outcome}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {status.data?.groups
          .filter((g) => g.partial)
          .map((g) => (
            <p key={g.id}>Partial rollout in {g.id}</p>
          ))}
      </Panel>
      {gateway && <InspectGateway key={gateway.id} gateway={gateway} />}
    </>
  );
}
