# SampleServiceDefaults

[README](README.md) · [Agent notes](AGENTS.md) · [GitHub issues](https://github.com/hallojoe/wafish/issues) · [Project index](../../docs/projects.md)

## Intro

This library adds shared telemetry, service discovery, and health defaults to the sample hosts.

```mermaid
flowchart TD
    Host["Sample host"] --> Defaults["AddServiceDefaults"]
    Defaults --> Telemetry["Logs, traces, and metrics"]
    Telemetry -->|"OTLP endpoint configured"| Collector["Telemetry collector"]
    Defaults --> Discovery["HTTP service discovery"]
    Defaults --> Checks["Health checks"]
    Host --> Mapping["MapDefaultEndpoints"]
    Mapping -->|"Development or orchestrated sample"| Endpoints["/health and /alive"]
    Endpoints --> Checks
```

## Real-world example

A request crosses the sample gateway and backend. Both hosts export related telemetry to the Aspire dashboard.

## Real-world value

Sample services use consistent diagnostics without repeating their instrumentation setup.

## What it does

- Register ASP.NET Core, HTTP client, runtime, and YARP telemetry sources.
- Enable OTLP export when an endpoint is configured.
- Add service discovery and development or orchestrated health endpoints.

## What it does not do

- Create an OTLP collector or run the Aspire dashboard.
- Add an HTTP resilience handler that duplicates gateway retry policy.

## Start here

Source project: [SampleServiceDefaults.csproj](SampleServiceDefaults.csproj).
Direct project reference: [Wafish.Client](../../src/Wafish.Client/README.md).

Build and verification commands are in [AGENTS.md](AGENTS.md). Future work is in [GitHub issues](https://github.com/hallojoe/wafish/issues).

## Telemetry without a collector

An absent or empty `OTEL_EXPORTER_OTLP_ENDPOINT` disables OTLP exporter registration.
The sample still starts, serves requests, and produces normal application logs.
Tracing and metric instrumentation remain available to local listeners.
No OTLP exporter runs or retries when no endpoint is configured.
Set the endpoint through host configuration when a collector is available.
The Aspire AppHost supplies its dashboard endpoint automatically.

The registered activity sources include the host application name and `Yarp.ReverseProxy`.
Metrics include ASP.NET Core, HTTP client, runtime, and YARP instruments.
HTTP client instrumentation preserves correlation across gateway and backend requests.
Sample backends add `gateway.destination.instance` to their request activity.

## Health-request filtering

Tracing excludes exact `/health` and `/alive` paths.
It also excludes configured `Gateway:Deployment:HealthCheck:Path`, `ReadyPath`, and `LivePath` values.
Their defaults are `/health`, `/ready`, and `/live`.
Path comparisons ignore case. Normal paths such as `/health/reports` remain traceable.
Probe filtering applies to server spans; an independently instrumented health-check client can still emit client spans.
Metrics remain enabled for health requests.
The regression `--sample-contracts` group verifies custom probe paths and exporter-free telemetry behavior.

The metrics pipeline includes `Wafish.Plugin.Metrics` route and cluster instruments when their bindings are enabled.
It also collects `Wafish.Plugin.Compression` byte, response, and codec-duration counters.
See [compression measurements](../../src/Wafish.Plugin.Compression/README.md#compression-measurements) for dimensions and calculation limits.

## Registration readiness

Set `Sample:RegistrationReadiness=true` to require local client registration for `/health`.
The option defaults to false. `/alive` remains independent. Health probes make no registration calls.

See [registration and operations](../../docs/registration-operations-contracts.md) for limits, configuration, and compatibility.

## Local configuration report

Set `Sample:TelemetryDiagnostics=true` to print an allowlisted startup registration report.
It requires Development or the orchestrated sample profile and defaults to false.
The report shows OTLP registration and instrumentation without configuration values or an HTTP endpoint.
See [usage, scope, and redaction](../../docs/telemetry-configuration.md).
