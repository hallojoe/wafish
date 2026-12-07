[![NuGet](https://img.shields.io/nuget/v/Wafish.svg)](https://www.nuget.org/packages/Wafish)
[![NuGet](https://img.shields.io/nuget/v/Wafish.ReactUi.svg)](https://www.nuget.org/packages/Wafish.ReactUi)
[![NuGet](https://img.shields.io/nuget/v/Wafish.Client.svg)](https://www.nuget.org/packages/Wafish.Client)
[![YARP](https://img.shields.io/badge/YARP-2.3.0-blue.svg)](https://github.com/microsoft/reverse-proxy)
[![.NET](https://img.shields.io/badge/.NET-10%20%7C%2011-purple.svg)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)

<img src="brand/cover-en.png" alt="Wafish — The reverse proxy & API gateway for .NET" width="100%"/>

---

**Wafish** is an API gateway for .NET 10 and .NET 11 built on [Microsoft YARP](https://microsoft.github.io/reverse-proxy/) 2.3.0.
It includes 16 built-in plugins, a management dashboard, an optional AI assistant, service discovery, and client registration.

- [Website](https://hallojoe.github.io/wafish/)
- [Documentation](https://hallojoe.github.io/wafish/docs/)
- [Presentation](https://hallojoe.github.io/wafish/presentation/)

## Releases

Publish a GitHub release to build and publish packages using its version tag, such as `1.1.0` or `1.1.0-rc.1`.
No version edit in build properties is required. Local builds use `0.0.0-dev`.
See the [package publishing workflows](docs/package-publishing.md) for setup, validation, and prerelease rules.

## Wafish vs. Bare YARP

Wafish uses YARP for proxy forwarding and destination selection.
Its additions provide management, persistence, and operational policies.

| Need | Bare YARP | Wafish |
|:-----|:----------|:-------------|
| Management UI | Build your own | ✅ Included, with private saved filters and column choices |
| Edit config at runtime | File reload and programmatic updates through configuration providers | ✅ Management API and UI, persistent revisions, previews, rollback, and audit |
| Security (WAF) | None | ✅ WAF plugin (IP allow/deny, SQLi, XSS, path traversal) |
| Microservice registration | None | ✅ One-line REST/gRPC + heartbeat recovery |
| Observability | Logging, distributed tracing, and .NET/ASP.NET Core metrics | ✅ Stored request logs, gateway metrics, health views, and circuit-breaker controls |
| Service discovery | Destinations supplied through configuration providers | ✅ Consul / Nacos / Eureka / K8s / HTTP-JSON / Static |
| AI assistant | None | ✅ Optional chat-based management with separate read and write permissions |
| Extensibility | Middleware, transforms, configuration providers, and policy extension points | ✅ Managed `IGatewayPlugin` lifecycle, bindings, ordering, and compatibility checks |

See Microsoft’s documentation for [configuration providers](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/yarp/config-providers),
[logging](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/yarp/diagnosing-yarp-issues?view=aspnetcore-10.0),
[distributed tracing](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/yarp/distributed-tracing?view=aspnetcore-10.0),
[framework metrics](https://learn.microsoft.com/en-us/aspnet/core/metrics/overview?view=aspnetcore-10.0),
and [YARP extension points](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/yarp/extensibility?view=aspnetcore-10.0).

---

## Architecture

```mermaid
flowchart LR
    clients["Proxy clients"]
    operators["Operators"]
    services["Backend services"]
    registries["Service registries"]

    subgraph gateway["Wafish Gateway"]
        ui["React dashboard"]
        admin["Administration API"]
        registration["REST / gRPC registration"]
        config["Configuration and snapshots"]
        discovery["Service discovery"]
        pipeline["Runtime plugin pipeline"]
        proxy["YARP reverse proxy"]
        storage[("SQLite storage")]

        ui --> admin
        admin --> config
        registration --> config
        discovery --> config
        config <--> storage
        config -.->|Active routes and destinations| proxy
        config -.->|Plugin bindings| pipeline
        pipeline --> proxy
    end

    operators --> ui
    clients --> pipeline
    services -->|Wafish.Client| registration
    registries --> discovery
    proxy --> services
```

The host selects runtime, administration, UI, and storage components.
Plugins provide redirects, WAF, rate limits, retries, circuit breaking, caching, compression, metrics, request logs, and service discovery.
See [package boundaries and hosting APIs](docs/architecture.md).

---

Enable [Wafish Messaging](docs/messaging.md) for website-scoped transactional email, subscriptions, and campaigns.

Serve private S3 objects and Azure blobs through [named media sources](docs/media.md).

## Highlights

- **Plugin architecture** — 16 first-party plugins provide request policies, redirects, metrics, logs, and service discovery.
- **Visitor login** — OIDC sessions protect website paths and support controlled downstream API token forwarding.
- **Administration login** — JWT, Basic authentication, API keys, TOTP, and optional WebAuthn authenticators for JWT accounts.
- **Traffic limits** — named local quotas, weighted request costs, Redis burst/sustained quotas, and trusted tenant partitions.
- **Compression** — allowed encodings, codec levels, savings metrics, and optional incremental streaming flushes.
- **Redirects** — fixed URLs, route templates, HTTPS enforcement, host allowlists, and request preview. Redirect routes can omit backends.
- **Visual dashboard** — routes, clusters, policies, health, logs, audit history, and private saved views for authenticated accounts.
- **Runtime dynamic routing** — create / edit clusters & routes without restarting; auto-persists and auto-recovers on restart.
- **Native YARP config editing** — dual-mode **form + JSON** editor that works directly on the standard YARP schema.
- **Multi-provider service discovery** — Consul, Nacos, Eureka, Kubernetes, HTTP-JSON, Static.
- **One-line client registration** — microservices register on startup and unregister on shutdown over REST or gRPC, with heartbeat self-healing.
- **AI assistant** — optional chat-based management with permission checks and confirmation for write tools.
- **Flexible deployment** — `Auto` / `AllInOne` / `Split` / `ProxyOnly` / `DashboardOnly` with role-based endpoints.

---

The sample serves the [React workspace](docs/react-ui.md) at `/console`. The old Razor interface has been removed.
Start the [community meetup sample](samples/Meetup/README.md) with Aspire. The [gateway profile](docs/aspire.md) runs two backend instances.
Use the [SonarQube guide](docs/sonarqube.md) for local analysis, .NET coverage, and CI quality gates.

## Quick Start

### Runtime only

Run `dotnet run --project samples/MinimalGateway` for a gateway with Runtime and SQLite only.
See the [minimal sample](samples/MinimalGateway/README.md) for backend configuration and independent package references.

### With administration

```bash
dotnet add package Wafish
dotnet add package Wafish.ReactUi
dotnet add package Wafish.Storage.Sqlite
```

```csharp
// Program.cs — Gateway
using Wafish.Extensions;
using Wafish.Runtime;
using Wafish.Administration;
using Wafish.ReactUi;
using Wafish.Storage.Sqlite;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddWafish();
builder.Services.AddWafishStorage();
builder.Services.AddWafishReactUi();

var app = builder.Build();
app.UseWafishGateway();   // includes MapReverseProxy
app.MapWafishAdministration();
app.MapWafishReactUi();
app.Run();
```

Dashboard: `http://localhost:5000/console`

To enable the AI assistant, call `builder.Services.AddWafishAI()` before `builder.Build()`.
Enable and configure the `AI` section using the [AI options](src/Wafish.Administration/Infrastructure/AIOptions.cs).

**Microservice** — auto-registers on startup, no extra code:

```bash
dotnet add package Wafish.Client
```

```csharp
builder.Services.AddWafishClient();
```

```json
{ "Gateway": { "Registration": { "GatewayUrl": "http://localhost:5000" } } }
```

### Recommended (multi-port + gRPC + hot reload)

```csharp
using Wafish.Extensions;
using Wafish.Runtime;
using Wafish.Administration;
using Wafish.ReactUi;
using Wafish.Storage.Sqlite;

var builder = WebApplication.CreateBuilder(args);
builder.UseYarpKestrelAutoConfig();           // multi-port / gRPC support
builder.Services.AddWafish();
builder.Services.AddWafishStorage();
builder.Services.AddWafishReactUi();
builder.Services.AddWafishAdministrationDeployment();  // deployment modes + health endpoints

var app = builder.Build();
app.UseWafishGateway();
app.MapWafishAdministration();
app.MapWafishReactUi();
app.Run();
```

> See the [sample gateway](samples/SampleGateway/README.md) and [HTTPS setup](docs/sample-https.md).

---

## Package Structure

See the [solution project guide](docs/projects.md) for project READMEs, architecture diagrams, and package dependencies.

| Package | Purpose | YARP |
|:--------|:--------|:---:|
| **Wafish** | Gateway core: dynamic routing, IP isolation, API auth, plugin execution | ✅ |
| **Wafish.Runtime** | Runtime startup, plugin lifecycle, state, and proxy middleware | via core |
| **Wafish.Administration** | Administration APIs, authentication, realtime services, and AI services | via runtime |
| **Wafish.ReactUi** | React administration workspace | via administration |
| **Wafish.Client** | One-line auto-registration (no YARP dependency) | ❌ |
| **Wafish.Storage.Sqlite** | SQLite storage with optional SQLCipher-compatible encryption | via storage |
| **Wafish.Storage.Abstractions** | Storage interfaces & entities | ❌ |
| **Wafish.Grpc** | gRPC registration protocol | ❌ |
| **Wafish.Plugin.Abstractions** | Plugin contract (`IGatewayPlugin`) | ❌ |
| **Wafish.Plugin.\*** | 16 first-party plugins across 15 implementation packages; see the catalog below | via core |

**.NET 10 and .NET 11**.

Build with the .NET 11 SDK selected by `global.json`. Install both ASP.NET Core runtimes for repository verification.
Applications can reference the Wafish packages from either `net10.0` or `net11.0`.
The gateway and administration regression runners use .NET 10 by default. Set `WafishTestFramework=net11.0` to run them on .NET 11.

---

## Feature Overview

| Area | What you get | Detail |
|:-----|:-------------|:-------|
| **Routing** | Dynamic clusters & routes, drag-sort priority, dual form/JSON editor, import/export, snapshot & rollback, audit log | [Guide](src/Wafish/README.md) |
| **External login** | OIDC, direct Google, and GitHub visitor sessions, protected pages, CSRF protection, and controlled API token forwarding | [Guide](src/Wafish.Plugin.ExternalLogin/README.md) |
| **Redirects** | Fixed and template targets, HTTPS enforcement, host allowlists, and preview; routes can omit backends | [Guide](src/Wafish.Plugin.Redirect/README.md) |
| **Administration authentication** | `None`, `DefaultJwt`, `CustomJwt`, `BasicAuth`, `ApiKey`, or a custom delegate; TOTP and optional JWT WebAuthn | [Security](docs/security.md) · [Authenticators](docs/administration-webauthn.md) |
| **Saved operator views** | Private named filters and column choices; account-owned persistence and restoration after sign-in | [Guide](docs/operator-views.md) |
| **Local quotas** | Named quotas across routes, weighted request costs, and bounded limiter partitions | [Guide](src/Wafish.Plugin.RateLimit/README.md) |
| **Distributed quotas** | Redis burst/sustained limits, trusted tenant partitions, rejection headers, and configured outage behavior | [Guide](src/Wafish.Plugin.RateLimit.Redis/README.md) |
| **Compression** | Gzip/Brotli selection and levels, savings metrics, and optional streaming flushes | [Guide](src/Wafish.Plugin.Compression/README.md) |
| **Security** | WAF: IP allow/deny, SQLi / XSS / path-traversal detection, request limits, security headers | [Guide](src/Wafish.Plugin.Waf/README.md) |
| **Observability** | Request logs (TraceID pairing, sanitization, sampling), real-time WebSocket stream | [Guide](src/Wafish.Plugin.ProxyLog/README.md) |
| **Monitoring** | Request / latency / status metrics (P50/P90/P99), health checks, circuit-breaker panel | [Guide](src/Wafish.Plugin.Metrics/README.md) |
| **Notification** | Webhook channels (DingTalk / HTTP), event rules with cooldown, delivery history | [Guide](src/Wafish.Administration/README.md) |
| **AI Assistant** | Optional chat-based management, permission-checked tools, write confirmation, streaming, and multiple providers | [Guide](src/Wafish.Administration/README.md) |
| **IP Isolation** | Route requests to a specific developer's instance by client IP for collaborative debugging | [Guide](src/Wafish/README.md) |
| **Client SDK** | Auto-register / unregister, heartbeat recovery, `GetServicesAsync` / `UpdateDestinationsAsync` | [Guide](src/Wafish.Client/README.md) |
| **Extensibility** | `IGatewayPlugin` contract, plugin-center management, hot-reconfigured bindings | [Guide](src/Wafish.Plugin.Abstractions/README.md) |
| **Config safety** | Auto-snapshot, rollback, `GET /api/config/apply-errors`, optional encrypted SQLite storage | [Guide](docs/architecture.md#configuration-transactions-arch-06-and-arch-07) |

---

## Service Discovery

`ServiceDiscoveryRefreshService` periodically resolves a cluster's destinations from a registry and publishes a new YARP snapshot — no restart. Bound per cluster (`service-discovery` plugin binding).

| Mode | Notes |
|:-----|:------|
| `Static` | Fixed endpoint list |
| `HttpJson` | Generic HTTP endpoint returning JSON endpoints |
| `Consul` | Healthy-instance filtering |
| `Nacos` | `healthyOnly` filter + `hosts` resolution |
| `Eureka` | JSON + `port.$` parsing + `UP` filtering |
| `Kubernetes` | ServiceAccount token + endpoints subsets |

Config: `Mode` (default `Static`), `Endpoint`, `ServiceName`, `Namespace` (`default`), `Scheme` (`http`), `RefreshSeconds` (`30`), `RequestTimeoutSeconds` (`5`).

---

## Built-in Plugins

Runtime registers all 16 plugins across 15 implementation packages.
Configure bindings through the plugin editor or administration API.
The Metrics package supplies both metric plugins. Each package link opens its configuration guide.

| ID | Scope | Package and guide | What it does |
|:---|:------|:------------------|:-------------|
| `route-authorization` | Route | [Wafish.Plugin.RouteAuthorization](src/Wafish.Plugin.RouteAuthorization/README.md) | Require authenticated scopes and claims before route responses |
| `request-aggregation` | Route | [Wafish.Plugin.Aggregation](src/Wafish.Plugin.Aggregation/README.md) | Combine bounded JSON calls with dependencies, write outcomes, NDJSON output, and policy-checked read caching |
| `claims-transform` | Route | [Wafish.Plugin.ClaimsTransform](src/Wafish.Plugin.ClaimsTransform/README.md) | Request-owned principal rules before authorization; downstream headers, queries, and paths |
| `external-login` | Route | [Wafish.Plugin.ExternalLogin](src/Wafish.Plugin.ExternalLogin/README.md) | OIDC, Google, and GitHub visitor sessions, all-device sign-out, signed OIDC logout, and controlled API token forwarding |
| `redirect` | Route | [Wafish.Plugin.Redirect](src/Wafish.Plugin.Redirect/README.md) | Fixed and template redirects, HTTPS enforcement, host allowlists, and preview |
| `waf` | Route | [Wafish.Plugin.Waf](src/Wafish.Plugin.Waf/README.md) | IP allow/deny, SQLi, XSS, path traversal, request limits, and security headers |
| `rate-limit` | Route | [Wafish.Plugin.RateLimit](src/Wafish.Plugin.RateLimit/README.md) | Fixed window, sliding window, token bucket, concurrency limits, weighted request costs, and named shared quotas |
| `rate-limit-redis` | Route | [Wafish.Plugin.RateLimit.Redis](src/Wafish.Plugin.RateLimit.Redis/README.md) | Distributed Redis limits, trusted tenant partitions, combined burst/sustained quotas, rejection headers, and configured outage behavior |
| `request-retry` | Route | [Wafish.Plugin.Retry](src/Wafish.Plugin.Retry/README.md) | Bounded retries, backoff, jitter, replay checks, deadlines, and shared retry budgets |
| `circuit-breaker` | Cluster | [Wafish.Plugin.CircuitBreaker](src/Wafish.Plugin.CircuitBreaker/README.md) | Destination failure tracking, recovery delays, and limited recovery probes |
| `compression` | Route | [Wafish.Plugin.Compression](src/Wafish.Plugin.Compression/README.md) | Configurable Gzip/Brotli encodings and levels, size rules, and savings metrics; optional streaming flushes |
| `response-cache` | Route | [Wafish.Plugin.Cache](src/Wafish.Plugin.Cache/README.md) | Bounded response caching, expiry, vary keys, shared fills, tags, and purge |
| `traffic-metrics` | Route | [Wafish.Plugin.Metrics](src/Wafish.Plugin.Metrics/README.md) | Request, error, latency, and byte measurements; OpenTelemetry export |
| `cluster-metrics` | Cluster | [Wafish.Plugin.Metrics](src/Wafish.Plugin.Metrics/README.md) | Cluster and destination measurements; OpenTelemetry export |
| `proxy-log` | Route | [Wafish.Plugin.ProxyLog](src/Wafish.Plugin.ProxyLog/README.md) | Request and response capture, optional bodies, sanitization, sampling, and persistence |
| `service-discovery` | Cluster | [Wafish.Plugin.ServiceDiscovery](src/Wafish.Plugin.ServiceDiscovery/README.md) | Periodic destination refresh from static configuration or supported registries |

---

## Administration workspace

Optional passkeys and FIDO2 security keys support JWT administration login. Configured TOTP remains required.
See [WebAuthn setup and recovery](docs/administration-webauthn.md).

Authenticated accounts can save named filters and visible columns. The selected view restores after sign-in or reload.
Log and audit views also retain server filters. Failed writes preserve current drafts.
API-key and anonymous access do not identify individual users and cannot save private views.
See [saved-view ownership, persistence, and limits](docs/operator-views.md).

## Samples and operational walkthroughs

| Scenario | What it demonstrates |
|:---------|:---------------------|
| [Aspire topology](docs/aspire.md) | Community meetups, lightweight gateway, and optional development profiles |
| [External login](samples/SampleExternalLogin/README.md) | Direct Google or GitHub login, optional Keycloak, protected static pages, application API tokens, and shared Redis sessions |
| [Blue-green deployment](docs/blue-green.md) | Health-checked cutover and targeted rollback |
| [Cancellable streaming](docs/cancellable-streaming.md) | Early delivery, cancellation, cache exclusion, compression, and retry deadlines |
| [Network faults](docs/network-faults.md) | Optional fault injection, retries, circuit recovery, stalled responses, and disconnects |
| [HTTP JSON discovery](docs/service-discovery-sample.md) | Membership changes, stale rejection, and recovery |
| [Telemetry configuration](docs/telemetry-configuration.md) | Optional redacted report of registered exporters and instrumentation |
| [Idempotent orders](docs/idempotent-sample-orders.md) | Bounded duplicate handling within one backend process; state is not shared across backends |
| [Multiple-destination benchmarks](tests/Wafish.Performance/Runner/README.md#multiple-destinations-r48) | Matched Native YARP and Wafish workloads, balancing policies, and destination request counts |

The [performance budget guide](docs/performance-budgets.md) covers baseline selection, compatibility, regression limits, and noise rejection.
The [initial CI baseline record](docs/performance-baseline-2026-11.md) includes qualification results and the rejected noisy repeat.

---

## Documentation

Documentation is maintained in this repository.

- **Getting started** — [Sample gateway](samples/SampleGateway/README.md) · [HTTPS setup](docs/sample-https.md) · [Aspire topology](docs/aspire.md)
- **Architecture** — [Package boundaries](docs/architecture.md) · [Project guide](docs/projects.md)
- **Dashboard** — [React workspace](docs/react-ui.md) · [Private saved views](docs/operator-views.md)
- **Security** — [Authentication and deployment](docs/security.md) · [WebAuthn](docs/administration-webauthn.md) · [Visitor login](src/Wafish.Plugin.ExternalLogin/README.md) · [WAF](src/Wafish.Plugin.Waf/README.md)
- **Plugins** — [Configuration guide](docs/guide/plugins.md) · [Plugin catalog](#built-in-plugins) · [Plugin contracts](src/Wafish.Plugin.Abstractions/README.md) · [Lifecycle](docs/plugin-lifecycle-contract.md)
- **Operations** — [Leases, readiness, policy controls, and diagnostics](docs/registration-operations-contracts.md)
- **Client SDK** — [Registration](src/Wafish.Client/README.md) · [Mutation outcomes](docs/mutation-contracts.md)
- **Storage** — [SQLite](src/Wafish.Storage.Sqlite/README.md) · [Offline inspection](tools/Wafish.Storage.Tool/README.md)
- **Development** — [SonarQube](docs/sonarqube.md) · [Regression checks](tests/Wafish.Regression/README.md) · [Benchmarks](tests/Wafish.Performance/Runner/README.md) · [Performance budgets](docs/performance-budgets.md)

---

## Contributing

We welcome contributions!

1. Fork the repo and create a feature branch (`git checkout -b feature/your-feature`).
2. Commit with a clear message describing the change and its purpose.
3. Keep the **API surface stable** — new features should ideally be added as plugins.
4. For new plugins, follow the `IGatewayPlugin` manifest conventions (id, display name, version, scope, capabilities) and provide a JSON Schema.
5. When changing Dashboard strings, update the `en-US` language pack.
6. Build the solution with **0 warnings / 0 errors** before submitting a Pull Request.

Report bugs and feature requests via GitHub Issues. All first-party packages are MIT-licensed.

---

## NuGet

| Package | NuGet |
|:--------|:-----:|
| **Wafish** | [![NuGet](https://img.shields.io/nuget/v/Wafish.svg)](https://www.nuget.org/packages/Wafish) |
| **Wafish.Runtime** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Runtime.svg)](https://www.nuget.org/packages/Wafish.Runtime) |
| **Wafish.Administration** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Administration.svg)](https://www.nuget.org/packages/Wafish.Administration) |
| **Wafish.ReactUi** | [![NuGet](https://img.shields.io/nuget/v/Wafish.ReactUi.svg)](https://www.nuget.org/packages/Wafish.ReactUi) |
| **Wafish.Client** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Client.svg)](https://www.nuget.org/packages/Wafish.Client) |
| **Wafish.Storage.Abstractions** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Storage.Abstractions.svg)](https://www.nuget.org/packages/Wafish.Storage.Abstractions) |
| **Wafish.Storage.Sqlite** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Storage.Sqlite.svg)](https://www.nuget.org/packages/Wafish.Storage.Sqlite) |
| **Wafish.Grpc** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Grpc.svg)](https://www.nuget.org/packages/Wafish.Grpc) |
| **Wafish.Plugin.Abstractions** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Plugin.Abstractions.svg)](https://www.nuget.org/packages/Wafish.Plugin.Abstractions) |
| **Wafish.Plugin.RouteAuthorization** | Source package; publication is separate. |
| **Wafish.Plugin.Aggregation** | Source package; publication is separate. |
| **Wafish.Plugin.ClaimsTransform** | Source package; publication is separate. |
| **Wafish.Plugin.ExternalLogin** | Source package; publication is separate. |
| **Wafish.Plugin.Cache** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Plugin.Cache.svg)](https://www.nuget.org/packages/Wafish.Plugin.Cache) |
| **Wafish.Plugin.CircuitBreaker** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Plugin.CircuitBreaker.svg)](https://www.nuget.org/packages/Wafish.Plugin.CircuitBreaker) |
| **Wafish.Plugin.Compression** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Plugin.Compression.svg)](https://www.nuget.org/packages/Wafish.Plugin.Compression) |
| **Wafish.Plugin.Metrics** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Plugin.Metrics.svg)](https://www.nuget.org/packages/Wafish.Plugin.Metrics) |
| **Wafish.Plugin.ProxyLog** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Plugin.ProxyLog.svg)](https://www.nuget.org/packages/Wafish.Plugin.ProxyLog) |
| **Wafish.Plugin.RateLimit** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Plugin.RateLimit.svg)](https://www.nuget.org/packages/Wafish.Plugin.RateLimit) |
| **Wafish.Plugin.RateLimit.Redis** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Plugin.RateLimit.Redis.svg)](https://www.nuget.org/packages/Wafish.Plugin.RateLimit.Redis) |
| **Wafish.Plugin.Redirect** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Plugin.Redirect.svg)](https://www.nuget.org/packages/Wafish.Plugin.Redirect) |
| **Wafish.Plugin.Retry** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Plugin.Retry.svg)](https://www.nuget.org/packages/Wafish.Plugin.Retry) |
| **Wafish.Plugin.ServiceDiscovery** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Plugin.ServiceDiscovery.svg)](https://www.nuget.org/packages/Wafish.Plugin.ServiceDiscovery) |
| **Wafish.Plugin.Waf** | [![NuGet](https://img.shields.io/nuget/v/Wafish.Plugin.Waf.svg)](https://www.nuget.org/packages/Wafish.Plugin.Waf) |

**.NET 10 and .NET 11** · **YARP 2.3.0**

---

## Build

Open `Wafish.slnx` or build from the repository root:

```bash
dotnet build Wafish.slnx -c Release
```

NuGet versions are defined in `Directory.Packages.props` for source, sample, test, and AppHost projects.
Keep package references versionless in project files.
The administration UI and API labels use English.

## Development tools and agent skills

Use the .NET 11 SDK selected by `global.json`, Node.js 24, and npm.
Use Python 3 for repository verification scripts.
Aspire CLI is optional for AppHost orchestration. APM CLI is required for agent skill setup.
APM 0.38.1 was used to validate this setup.

```bash
dotnet --version
node --version
npm --version
dotnet tool restore
apm install --frozen
apm compile
```

[apm.yml](apm.yml) is the agent entry point. [apm.lock.yaml](apm.lock.yaml) pins resolved dependencies and deployment records.
Microsoft .NET and Aspire skills use pinned Git repository references.
Local [Wafish skills](.apm/skills/) cover builds, tests, diagnostics, plugins, benchmarks, and packages.
Edit [.apm/instructions/wafish.instructions.md](.apm/instructions/wafish.instructions.md) for global instructions, then compile.
The generated root [AGENTS.md](AGENTS.md) uses a managed section. Scoped project instructions remain authoritative within their scope.
Downloaded dependencies and generated skill installations are ignored.

For dependency updates, change the Git revision deliberately, run `apm install`, and review the lockfile and imported instructions.
Run `apm audit --ci` and `apm compile --validate` before committing updates.

## License

[MIT](LICENSE)

### Managed deployment

Run one controller with multiple certificate-enrolled gateways and deployment groups.
See [managed deployment](docs/managed-deployment.md) for canaries, revision tracking, rollback, and offline recovery.

ExternalLogin can issue audience-specific application JWTs for protected API destinations.
See [visitor API tokens](docs/visitor-api-tokens.md) for Google and GitHub support APIs, account storage, and signing keys.

Live visitor providers support explicit startup import, draft validation, and deployment-group activation.
See [provider management](docs/visitor-provider-management.md) for API, console, and credential-reference configuration.

Visitors can explicitly link login methods through an optional account page.
See [account linking](docs/visitor-account-linking.md) for consent, identity ownership, and session revocation.
Google account changes require signed recent authentication. Account selection alone is insufficient.
See [Redis Cluster setup](docs/visitor-redis-cluster.md) for the optional key layout and offline session migration.
