# EnhancedYarp

[README](README.md) · [Agent notes](AGENTS.md) · [GitHub issues](https://github.com/hallojoe/wafish/issues) · [Project index](../../../docs/projects.md)

## Intro

This executable hosts Wafish variants for performance and resilience scenarios.

```mermaid
flowchart LR
    P0["Runner mode selection"]
    P1["EnhancedYarp host composition"]
    P2["Configured gateway pipeline"]
    P3["Shared performance backend"]
    P0 --> P1
    P1 --> P2
    P2 --> P3
```

## Real-world example

The runner selects a mode to compare core registration, storage, runtime services, retry, or circuit behavior.

## Real-world value

Separate host modes help locate the cost and behavior of additional gateway components.

## What it does

- Listen on loopback port 5302 and forward to the performance backend.
- Select host composition with the --mode option.
- Create supported retry and circuit bindings for their functional scenarios.

## What it does not do

- Prove a feature is active merely because a mode has that feature in its name.
- Provide a production deployment or reusable business backend.

## Start here

Source project: [EnhancedYarp.csproj](EnhancedYarp.csproj).
Direct project references: [Wafish](../../../src/Wafish/README.md), [Wafish.Administration](../../../src/Wafish.Administration/README.md), [Wafish.Storage.Sqlite](../../../src/Wafish.Storage.Sqlite/README.md).

Examples include `--mode=host-native`, `--mode=core`, `--mode=full`, `--mode=retry`, and `--mode=circuit`.
Use the [runner](../Runner/README.md) instead of starting conflicting benchmark processes manually.

Build and verification commands are in [AGENTS.md](AGENTS.md). Future work is in [GitHub issues](https://github.com/hallojoe/wafish/issues).

## Review fixes 4–7

WAF, rate-limit, logging, retry, and circuit modes install explicit bindings. Health returns 503 until activation and validation finish.
Unknown modes fail startup. Proxy log settings use `Gateway:ProxyLog`.
`full` enables pipeline composition without implicit route or cluster policies.

## Benchmark isolation and metadata

Listener and upstream origins must use loopback and match the selected transport.
The default remains exact HTTP/1.1 over cleartext.
See [matched transports](../Shared/README.md#matched-transports-r43) for HTTP/2, TLS, and certificate setup.
The runner validates workload status and payload before measurement.
Preflight has a five-second deadline and a four-MiB response limit.

`/benchmark/manifest` exports normalized configuration and a SHA-256 configuration hash.
Reports retain these manifests beside each measured configuration hash.
Secrets in named credential fields are redacted before hashing.

Set `--listen-url` and `--backend-url` to select isolated addresses.

`--data-root` selects this host's database directory. Pooling is disabled.
The runner assigns a private directory for every host instance.
Readiness waits for validated bindings and required running resources.
The manifest includes effective routes, clusters, plugin versions, settings, and resource states.
Transient resource identifiers and timestamps do not affect the configuration hash.

## Explicit plugin sets (R47)

`--mode=plugins --plugins=waf+rate-limit` installs an explicit route plugin combination.
Use `--plugins=none` for an unbound Wafish comparison.
Supported IDs, preset settings, and runner examples are in the [combination guide](../Runner/README.md#plugin-combinations-r47).
Each binding uses its manifest order and passes schema validation.
Health remains unavailable until the selected plugins match the active plans and their resources are ready.
Manifests record requested selection and effective binding configuration for each run.

## Multiple destinations

Use `--backend-urls` and `--load-balancing-policy` for bounded destination lists and explicit balancing.
The singular `--backend-url` remains supported.
See the [runner guide](../Runner/README.md#multiple-destinations-r48) for supported policies and matching transport requirements.
The effective cluster manifest includes all destinations and the selected policy.
