# Wafish.Ingress (prototype)

Compiles a deliberately limited provider-neutral direct-routing model into Caddy JSON and Traefik YAML (JSON flow syntax). It is not connected to the existing gateway, administration, or Aspire publication pipeline. Existing YARP behavior is untouched. No dependencies outside the .NET base libraries.

## Run

From the repository root, using the SDK selected by global.json:

    dotnet run --project tests/Wafish.Ingress.Regression/Wafish.Ingress.Regression.csproj

## Boundaries

- Only exact hostnames, HTTP origin destinations and round-robin routing are modeled. No automatic translation of existing YARP routes or plugins is attempted; a future adapter must reject every unsupported match, transform or policy before allowing direct routing.
- Caddy output replaces the entire running configuration. Use only with an explicitly dedicated Caddy instance; configure the admin listener, storage and bootstrap appropriately. Do not expose its management API publicly.
- Traefik needs a configured HTTPS entry point, certificates or ACME resolver, and a watched dynamic directory. The file writer owns only wafish-managed.yaml. Use a single authorized writer and a dedicated directory or configuration namespace.
- File delivery is not proof of Traefik activation. Desired/applied revisions, provider verification, drift detection, rollback and health checks still need implementation.
- No Aspire networking or certificate trust setup is included. Tests here are structural, not live proxy acceptance tests.

Next: introduce a fail-closed adapter at the existing snapshot publication boundary; preserve YARP by default; model route execution ownership explicitly; implement provider status/reconciliation; add both Aspire resources and common live tests before enabling production routes.

An opt-in Aspire IngressSmoke profile now supplies isolated native proxy fixtures. The separate [adapter](../Wafish.Ingress.Adapter/README.md) provides a read-only projection of active Wafish hosts to a Wafish proxy origin. Neither enables external deployment of live Wafish configuration.

## Explicit deployment coordinator

The coordinator serializes writes to one selected provider and keeps desired revision separate from the last revision observed. Caddy reads the running JSON configuration; Traefik checks managed router and service names, enabled state and core settings via its private rawdata API. A timeout or failed write is unverified, not proof of rollback. Retrying an identical revision is allowed; stale revisions and changed contents at the same revision are rejected in-process. The API clients must target explicitly dedicated private management endpoints. This is not a proof of end-to-end traffic, certificate health, or equivalent policy semantics. Status and revision checks are process-local by default; an optional journal can preserve deployment evidence. No automatic Wafish publication or direct routing is enabled.

## Live acceptance checks

On a Docker-capable Linux host, run `bash scripts/check-native-ingress.sh` from the repository root. The script starts pinned disposable Caddy, Traefik and whoami images on a dedicated network, publishes random loopback-only ports, and runs the same native deployment checks against both proxies. It verifies hostname isolation, two destinations serving requests, removal of a destination and deletion of a hostname. It cleans up only the fixture containers and network it creates. TLS verification is disabled solely in the loopback test client; this is not a trusted TLS or production deployment test. The pull request build executes this script after the structural regression runner.

## Optional deployment journal and read-only reconciliation

Supply a FileIngressDeploymentJournal and stable journalScope when constructing the coordinator. Use a precreated private state directory, a distinct scope per dedicated provider instance, and an exclusive writer. The journal stores only provider identity, scope, configuration fingerprint and revision/status evidence; it does not store generated configuration or credentials. Intent is persisted before writing to the provider. File replacement is atomic on a supported local filesystem, but this is not a distributed lock or power-loss durability guarantee.

After restart the last observation is historical and status starts Unverified. RecheckAsync compares the exact previously attempted revision and compiled fingerprint against the provider without writing configuration. A mismatch is Unverified. The caller may explicitly retry the same revision or deploy a greater revision. A journal requires a revision source that remains monotonic across restarts. The snapshot synchronizer uses SynchronizeDesiredAsync, which allocates an independent monotonic deployment sequence from the journal, rather than persisting the process-local snapshot version. Identical native content is re-observed before a write is skipped; a confirmed mismatch permits an explicit repair using the same deployment sequence. A failed observation is not permission to overwrite the provider. Use only one revision mode and one writer per journal scope. Corrupt or mismatched journal records fail closed. No automatic redeployment is performed.

## Conservative automatic reconciliation

`ReconcileDesiredAsync` shares the deployment lock with manual synchronization. It requires an initial explicit synchronization, checks unchanged desired content without a write, and verifies the previous known native configuration before deploying changed content. Drift, unavailable observations and an unknown previous baseline are not authorization to overwrite. The prior native configuration is only cached in memory; after restart, changed content without a matching re-observation requires explicit synchronization. The dedicated provider must have a single authorized writer: observation followed by a write is not a distributed compare-and-swap. The experimental SampleGateway worker is separately opt-in and does not enable direct routing.

## Active native health checks

Native direct applications may declare an optional `IngressHealthCheck` with a relative path, interval (2–59 seconds), shorter timeout and exact successful 2xx status. Both providers use active GET probes and do not follow redirects. Health checks are deliberately not added to Wafish-inline projections. The portable load-balancing setting explicitly supports equal-weight round robin; unknown policies are rejected instead of approximated. Traefik observation checks configured probe fields as well as destinations. The Docker suite tests exclusion of an unavailable destination; full backend recovery, weighted balancing and runtime health reporting remain open. Provider references: [Caddy active checks](https://caddyserver.com/docs/caddyfile/directives/reverse_proxy#active-health-checks), [Traefik 3.5 services](https://doc.traefik.io/traefik/v3.5/reference/routing-configuration/http/load-balancing/service/).
