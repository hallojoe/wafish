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

## Explicit host-owned file certificates

For an exclusively managed native proxy, a trusted host can set `IngressConfiguration.FileCertificates` to a non-null collection of `IngressFileCertificate` values before compilation. Every active exact hostname needs one unique certificate/key pair. An empty deployment uses an empty collection; null preserves the previous provider mode. Only absolute POSIX PEM file references are accepted. The compiler does not open files or receive private key bytes. Files must be mounted read-only and readable only by the provider's authorized account.

Caddy loads the referenced files and disables automatic HTTPS management and redirects for this mode, while retaining explicit TLS policies. Traefik loads certificates through its file provider, uses TLS 1.2 or newer and enables strict SNI on the dedicated instance's default TLS options. Caddy internal issuance and Traefik's ACME resolver cannot be combined with this mode. This is a dedicated HTTPS-only ingress configuration; upstream connections remain HTTP. The certificate catalog, its paths and the private keys are host-owned, not editable through the administration API. The development SampleGateway does not currently select file certificate mode.

### Rotation and verification

1. Issue a new certificate externally, validate its exact DNS SANs, chain, key correspondence and dates, then place the certificate chain and key in new immutable provider-local PEM paths. Do not overwrite or symlink-switch existing paths. Avoid overlapping or wildcard SANs in this first profile.
2. Submit the updated references as a new explicit desired configuration. The changed paths change the native fingerprint. Keep the prior file generation accessible for an explicit rollback at a new revision.
3. Separately verify each listener with `IngressTlsProbe.ObserveAsync`, the exact hostname, trusted listener IP, and expected SHA-256 leaf fingerprint obtained from the independently approved certificate. It authenticates the hostname and chain without a permissive validation callback, rejects the wrong certificate generation, and returns expiry. Public CA probes use system trust and online revocation checks; an explicitly supplied private root uses custom trust without revocation checking.
4. Only after successful TLS and traffic verification should the host retire unused certificates according to its connection-draining and rollback policy.

Provider configuration observation remains separate from TLS service verification. In particular Traefik's rawdata observer cannot establish which certificate is served, and a successful deployment status does not establish trusted TLS, continuous health, or automatic rollback. Same-path file edits do not change the configuration fingerprint and are unsupported. The first implementation does not issue certificates, manage ACME accounts, upload private keys, enforce SAN exclusivity inside remote files, schedule renewals, or wire certificate evidence into the administration UI.

The disposable Docker fixture generates its own CA without installing it into system trust, loads two distinct leaf generations in both proxies, and verifies trusted handshakes, rotation, wrong fingerprint, hostname and untrusted-chain rejection, and trusted HTTPS forwarding. These tests complement existing routing checks; they do not prove production certificate renewal or orchestrator security.

Provider references: [Caddy certificate loaders](https://caddyserver.com/docs/json/apps/tls/certificates/), [Caddy automatic HTTPS settings](https://caddyserver.com/docs/json/apps/http/servers/), [Traefik 3.5 TLS options](https://doc.traefik.io/traefik/v3.5/reference/routing-configuration/http/tls/tls-options/).

## Provider-owned ACME certificates

The trusted host can explicitly construct an `IngressAcmeProfile` for one dedicated native proxy. It supplies the HTTPS directory URL, account contact email, independently approved exact DNS names, private persistent storage directory and optionally the PEM root used to authenticate a private ACME API endpoint. This mode is mutually exclusive with the file certificate profile, Caddy internal issuance and an independently named Traefik resolver. The copied hostname allowlist is not editable through administration. Compilers reject a desired configuration containing any unapproved hostname before issuing a provider write. A disabled or absent route does not request new issuance.

```csharp
var acme = new IngressAcmeProfile(
    new Uri("https://acme-v02.api.letsencrypt.org/directory"),
    "ops@example.com",
    ["app.example.com"],
    "/var/lib/wafish-acme");
var caddy = new CaddyIngressCompiler(acmeProfile: acme);
var traefik = new TraefikIngressCompiler(acmeProfile: acme);
var startup = traefik.CompileAcmeStartupConfiguration();
```

The example is illustrative only: use names that you control, a real contact address and a dedicated storage volume. The host must explicitly expose port 443 to the selected CA and ensure that DNS resolves each approved name to the correct proxy. TLS-ALPN-01 requires that the provider terminate the challenge TLS connection directly. This initial profile does not use HTTP-01, DNS-01, wildcard names, on-demand issuance, external account binding or an insecure ACME client.

- **Caddy:** the complete dedicated instance configuration includes a file-system storage root and an exact-subject ACME policy. HTTP challenges and implicit HTTP redirects are disabled; the retry CA is the same explicit directory.
- **Traefik:** install the generated startup fragment when starting the provider, alongside the owned file provider and private admin API configuration. The fragment declares an HTTPS entry point and the ACME resolver using TLS-ALPN-01 and a persistent `acme.json` file. The dynamic routers refer to the profile-derived resolver name, preventing accidental reference to an old startup profile when settings change. Startup configuration changes require an explicit provider restart; writing dynamic configuration alone cannot change or prove the static resolver settings.

Mount the dedicated state directory read-write only to the native provider's service account, with directory permissions 0700 and Traefik's state file 0600. The optional private ACME endpoint root is a read-only public certificate. Use a distinct private directory per provider, environment and CA trust/account scope; do not share with another proxy or the Wafish journal. Treat CA endpoint/root settings as trusted host configuration and use versioned paths when changing roots. Never copy account keys or the certificate storage file into Wafish configuration, logs or backups without appropriate secret protection. Retain the prior state and review/fingerprint the new desired configuration on a CA change.

### Renewal and observation

The provider owns certificate issuance and its native renewal schedule; Wafish does not duplicate its ACME client or store CA credentials. The current profile assumes a standard 90-day certificate policy for Traefik's default renewal timing; other certificate durations and CAs with alternate challenge requirements are not qualified. The disappearance of a route is not certificate revocation or deletion of stored account/certificate material. Traefik may continue renewing unused stored certificates, so removal and revocation need an explicit provider-specific lifecycle policy.

Use `IngressTlsProbe.ObserveIssuedAsync` to validate the actual hostname and chain on the independently approved listener and return the current leaf fingerprint and expiry, allowing a valid renewed leaf. It does not assert which ACME account issued the leaf, and configuration observation remains separate from TLS service readiness. Public CA probes use system trust and online revocation checks; the optional private issuing root is distinct from the ACME endpoint root and disables revocation checking. The earlier `ObserveAsync` retains strict expected-fingerprint checks for PEM deployments.

The isolated `scripts/check-acme-ingress.sh` fixture starts a pinned Pebble test CA, validates real TLS-ALPN-01 challenges without a validation bypass, verifies the issued site certificate chain and HTTPS backend routing for both native proxies, and restarts the providers while retaining their state to check the same trusted leaf is reused. It must not be used as a production CA. This checks initial issuance and persistent restart behavior, not a time-advanced renewal or public CA operation. Production service integration, periodic expiry checks, certificate UI, issuance failure handling and scheduled renewal qualification remain open.

Provider references: [Caddy ACME JSON](https://caddyserver.com/docs/json/apps/tls/automation/policies/issuers/acme/), [Traefik 3.5 ACME resolver](https://doc.traefik.io/traefik/v3.5/reference/install-configuration/tls/certificate-resolvers/acme/), [Pebble local test CA](https://github.com/letsencrypt/pebble).
