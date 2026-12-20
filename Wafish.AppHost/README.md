# Wafish.AppHost

[README](README.md) · [Agent notes](AGENTS.md) · [GitHub issues](https://github.com/hallojoe/wafish/issues) · [Project index](../docs/projects.md)

## Intro

The default [community meetup sample](../samples/Meetup/README.md) runs an Astro site, booking API, worker, PostgreSQL, Mailpit, Redis, and Keycloak.

Start the meetup sample from the repository root:

```bash
aspire start --apphost Wafish.AppHost/Wafish.AppHost.csproj --non-interactive
```

Open **Meetup homepage** in Aspire. Food Club uses `foodclub.dev.localhost:7443`. Developer Group uses `developergroup.dev.localhost:7443`. See the [walkthrough](../samples/Meetup/README.md#book-the-last-seat) for local credentials and waitlist promotion.

## Lightweight gateway profile

Select `SampleProfile=Gateway` for the following topology.

```mermaid
flowchart TD
    AppHost["Aspire AppHost"] --> Gateway["SampleGateway"]
    AppHost --> Backends["Two SampleLocalService instances"]
    Gateway -->|"proxy requests"| Backends
    Gateway --> Data["Persistent SQLite data"]
    Gateway -. "telemetry" .-> Dashboard["Aspire dashboard"]
    Backends -. "telemetry" .-> Dashboard
    AppHost -. "EnableSecondGateway" .-> Second["Second gateway"]
    AppHost -. "EnableNetworkFaults" .-> Faults["Local fault backend"]
    AppHost -. "EnableServiceDiscovery" .-> Catalog["HTTP JSON catalog"]
    AppHost -. "EnableRedis" .-> Redis["Redis"]
    AppHost -. "EnableSonarQube" .-> Sonar["SonarQube"]
    Sonar --> Postgres["PostgreSQL"]
```

## Real-world example

A developer starts one gateway and two backends, then uses the dashboard to trace a request across them.

## Real-world value

One topology supplies endpoint wiring, generated credentials, health dependencies, and local observability.

## What it does

- Start a gateway and two backend instances with assigned endpoints.
- Optionally add a second gateway, Redis, SonarQube with PostgreSQL, and a local fault fixture.
- Persist sample gateway data and generated secret parameters.
- Use `EnableGitHubLogin=true` for direct GitHub visitor login and a JWT-protected support API without Keycloak. See the [credential setup](../samples/SampleExternalLogin/README.md#direct-github-profile).

## What it does not do

- Run a SonarQube analysis merely by starting the server.
- Deploy a production environment or add Aspire dependencies to reusable libraries.

## Start here

Source project: [Wafish.AppHost.csproj](Wafish.AppHost.csproj).
Direct project references: [SampleGateway](../samples/SampleGateway/README.md), [SampleLocalService](../samples/SampleLocalService/README.md).

Start from the repository root:

```bash
SampleProfile=Gateway aspire start --apphost Wafish.AppHost/Wafish.AppHost.csproj --non-interactive
```

See [topology options](../docs/aspire.md) and [SonarQube analysis](../docs/sonarqube.md).
The lightweight gateway profile needs no container runtime. Redis and SonarQube require one.

The resource table links to the gateway console at `/console` and backend details at `/api/local-service/instance`.
The gRPC endpoint appears only in resource details. It requires an HTTP/2 client and cannot open in a browser.
Service root paths have no page and return HTTP 404.
See [browser-link verification](../ARCHIVE.md#archive-tests-wafish-regression-evidence-aspire-dashboard-links-readme-md).

Build and verification commands are in [AGENTS.md](AGENTS.md). Future work is in [GitHub issues](https://github.com/hallojoe/wafish/issues).

## Isolated persistent state

`TopologyId` selects separate database directories, generated credentials, and optional container volumes.
The default identifier is `default`. Use `UseLegacyTopologyState=true` to reopen previous state.
The compatibility option requires the default identifier and never deletes existing volumes.
Run `python scripts/check-topology.py` for controlled restart verification.
SonarQube readiness accepts only an exact `UP` status. Invalid, unavailable, and timed-out responses remain unhealthy.

## External login sample

Set `EnableExternalLogin=true` to start the optional visitor gateway, static site, support API, Keycloak, and Redis.
Set `EnableSecondVisitorGateway=true` to verify shared visitor sessions across two gateways.
This profile requires a container runtime and trusted development certificates.
See the [sample guide](../samples/SampleExternalLogin/README.md) for ports, generated credentials, and browser verification.

Set `EnableGoogleLogin=true` for direct Google OIDC login without Keycloak or GitHub credentials.
Enable both Google and GitHub flags for one shared visitor gateway and login selector.
Set `EnableVisitorAccountLinking=true` to enable account management in direct-provider profiles.
Google account changes require signed authentication within five minutes. See [account linking](../docs/visitor-account-linking.md).
Direct-provider profiles cannot run with `EnableExternalLogin=true`.
Combined mode retains GitHub resource names and persistent state. Google-only mode uses separate `google-*` state.
See [Google credentials and startup](../samples/SampleExternalLogin/README.md#direct-google-profile).
Source: [direct-provider resources](DirectLoginResources.cs).

## Optional network faults

Set `EnableNetworkFaults=true` to add the container-free `fault-backend` resource.
It exposes bounded delays, stalled responses, disconnects, and transient failures on loopback.
It does not intercept ordinary backend traffic or automatically create proxy routes.
See the [fault walkthrough](../docs/network-faults.md) and run `python3 scripts/check-network-faults.py` when this AppHost is stopped.

## Optional HTTP JSON discovery

`EnableServiceDiscovery=true` adds a bounded local catalog for the existing sample backends.
The ordinary gRPC registration remains independent. The profile requires no containers.
The [discovery walkthrough](../docs/service-discovery-sample.md) creates real bindings and demonstrates membership changes, stale rejection, and recovery.
Run `python3 scripts/check-service-discovery.py` only when the target AppHost is stopped.

## Optional telemetry configuration report

Set `EnableTelemetryDiagnostics=true` to print registration reports in each sample resource console.
The switch includes the optional second gateway and discovery catalog. It defaults to false.
Reports omit configuration values and describe sample registration, not collector connectivity.
See [inspection and verification](../docs/telemetry-configuration.md).

The separate `console` resource connects to the primary gateway. Its root page opens the target picker. The gateway also retains its embedded console.

## Native ingress smoke profile (experimental)

Run both Caddy and Traefik with two disposable whoami containers and configuration generated by the .NET ingress compilers:

```bash
SampleProfile=IngressSmoke TopologyId=ingress-smoke aspire start --apphost Wafish.AppHost/Wafish.AppHost.csproj --non-interactive
```

A container runtime is required. The existing Gateway and Meetup profiles are unchanged. No Wafish runtime or administration service starts in this isolated smoke profile. No admin API is published. Use the allocated HTTPS ports listed in Aspire for native-caddy and native-traefik. For each proxy, substitute its port for PORT in the following disposable local fixture checks:

```bash
for i in 1 2 3 4; do curl -ksS --resolve native.dev.localhost:PORT:127.0.0.1 https://native.dev.localhost:PORT/; done
curl -ksS --resolve other.dev.localhost:PORT:127.0.0.1 https://other.dev.localhost:PORT/
```

The first hostname should show alternating backend identities and the second should consistently show the first backend. The test deliberately skips certificate verification only for the isolated fixtures (Caddy internal CA, Traefik default self-signed certificate). It does not validate trusted TLS or production certificate management. Image tags, actual container connectivity and the smoke procedure require live verification.

## Integrated native ingress gateway (experimental)

Run one native proxy, SampleGateway, and SampleLocalService together. These profiles require no containers or administrator privileges.

On Linux x64, run the [installer](../scripts/install-local-ingress.sh) once from the repository root.
It verifies the release checksums and installs Caddy 2.10.2 and Traefik 3.5.4 in `Wafish.AppHost/.data/ingress-tools/`.

```bash
bash scripts/install-local-ingress.sh
```

On other platforms, put the selected executable on `PATH`.
The AppHost checks `Ingress__Executable` first, then the local tools directory, then `PATH`.
Use a dedicated process. Synchronization replaces the Caddy configuration.

Select one [launch profile](Properties/launchSettings.json) in your IDE or run one command from the repository root.

```bash
aspire run --apphost Wafish.AppHost/Wafish.AppHost.csproj --launch-profile ingress-caddy
# Or
aspire run --apphost Wafish.AppHost/Wafish.AppHost.csproj --launch-profile ingress-traefik
```

Each profile selects `SampleProfile=IngressGateway` and uses its own topology directory and API key.
Press Ctrl+C before switching providers. Both profiles use the same ports.

1. In Aspire, open the `ingress-gateway` resource and reveal `Gateway__Dashboard__Auth__ApiKey`.
2. Open [Wafish administration](http://localhost:17520/console) and sign in with that key.
3. Select **Configuration → Native ingress**. Check that the preview includes `native.dev.localhost`.
4. Select **Review synchronization**, then **Synchronize**. Repeat after restarting the profile.
5. Check that the following request returns `ingress-service`.

```bash
curl -kfsS --resolve native.dev.localhost:17443:127.0.0.1 https://native.dev.localhost:17443/api/local-service/instance
```

Use `-k` only for this local check. Caddy uses an internal certificate without installing its root.
Traefik uses a self-signed certificate. The proxy accepts only the sample GET request.

To [check both profiles](../scripts/check-aspire-ingress.py), stop the AppHost and run `python3 scripts/check-aspire-ingress.py`.
The check uses temporary data, separate ports, and curl.

### Administration API

To synchronize from a shell, set `INGRESS_API_KEY` to the generated key. Keep it private.

```bash
base=http://127.0.0.1:17520/wafish/api/ingress
curl -fsS -H "X-Api-Key: $INGRESS_API_KEY" "$base/preview"
# Substitute the revision returned in preview for REVISION.
curl -fsS -X POST -H "X-Api-Key: $INGRESS_API_KEY" "$base/synchronize/REVISION"
curl -fsS -H "X-Api-Key: $INGRESS_API_KEY" "$base/status"
```

Override ports with `Ingress__HttpsPort` (17443), `Ingress__AdminPort` (17019), `Ingress__GatewayPort` (17520), `Ingress__ProxyPort` (17521), and `Ingress__GrpcPort` (17522).

### Optional automatic reconciliation

Set `Ingress__AutomaticReconciliation=true` for the integrated development profile to opt into the worker. First use the Native ingress workspace or the synchronization API to approve the initial configuration. The worker checks every five seconds when healthy; blocked or failed checks back off for 30 seconds. It applies changed hostname configuration only after observing the previous known native configuration. It never bootstraps an unapproved provider or overwrites detected drift automatically. After restart, a matching persisted fingerprint may be re-observed; changed intent without the previous baseline requires manual synchronization. This feature assumes one writer and a dedicated provider, not shared infrastructure. Wafish runtime policies still apply to every projected hostname.

### Hybrid native direct fixture

Add `Ingress__EnableDirectFixture=true` to the IngressGateway command for either provider. The optional profile uses separate topology state and a dedicated native-only backend. After explicit synchronization, request `https://direct.dev.localhost:17443/api/local-service/instance` using curl's `--resolve direct.dev.localhost:17443:127.0.0.1` and fixture-only `-k`. It should return instance `ingress-direct-service` without the `X-Wafish-Inline-Fixture` response header. The existing `native.dev.localhost` sample should return `ingress-service` with `X-Wafish-Inline-Fixture: true`. Both are development-only fixtures. The direct application has no Wafish request-time security policy; its own fixture middleware restricts paths. Native configuration is cleared on integrated fixture startup to avoid serving stale direct routes before ownership initialization, and explicit synchronization is required to restore them if observation detects drift. Do not use this profile for production.

Linux acceptance check after a Release solution build: `python3 scripts/check-hybrid-ingress.py`. This starts the same sample composition directly with disposable host-network Docker proxies rather than starting Aspire itself. It checks both execution paths and management isolation; it requires a Linux Docker host and curl.

For staged administrator selection of the hybrid fixture, add `Ingress__ManageApplications=true` alongside `Ingress__EnableDirectFixture=true` and leave automatic reconciliation off. The native application starts disabled; use the authenticated applications API to stage its selection and explicitly synchronize the preview's snapshot and selection revisions. Existing unmanaged hybrid fixtures are unchanged.
