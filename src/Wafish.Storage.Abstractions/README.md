# Wafish.Storage.Abstractions

[README](README.md) · [Agent notes](AGENTS.md) · [GitHub issues](https://github.com/hallojoe/wafish/issues) · [Project index](../../docs/projects.md)

## Intro

This project defines storage interfaces and data records used by gateway and administration services.

```mermaid
flowchart LR
    P0["Gateway and administration services"]
    P1["Storage contracts"]
    P2["Selected provider"]
    P3["Persistent data"]
    P0 --> P1
    P1 --> P2
    P2 --> P3
```

## Real-world example

A host selects SQLite today. Another storage provider can implement the same repository contracts later.

## Real-world value

Business services can use storage operations without embedding database-specific SQL.

## What it does

- Define repositories for configuration, plugins, logs, audits, AI records, and webhooks.
- Define versioned configuration snapshots and storage options.
- Provide stable identity helpers and persistence entities.

## What it does not do

- Open database connections or run schema migrations.
- Guarantee provider behavior without a concrete implementation and tests.

## Start here

Source project: [Wafish.Storage.Abstractions.csproj](Wafish.Storage.Abstractions.csproj).
This project has no direct solution project references. Package and framework references remain in its project file.

Build and verification commands are in [AGENTS.md](AGENTS.md). Future work is in [GitHub issues](https://github.com/hallojoe/wafish/issues).

## Review fixes 4–7

`GetBindingsSnapshotAsync` returns bindings and their storage revision.
`CommitBindingsAsync` applies upserts and deletions atomically against that revision.
Stale revisions throw `BindingRevisionConflictException`. Unsupported providers fail explicitly.
Revisions increase monotonically; one batch can advance the revision more than once.

## Query bounds and ordering

Requested history and log limits clamp to 1–500. Empty datasets still return empty collections.
Proxy-log pages use 64-bit offsets. Page numbers below one select the first page.
Proxy-log string filters are limited to 1,024 characters. Longer filters throw `ArgumentException`.
The administration history endpoint retains its 200-row limit and returns HTTP 400 for oversized filters.

Proxy logs sort by timestamp descending, then numeric ID descending. Counts and rows share a read transaction.
Configuration history uses creation time descending, then version ID descending.
Audit history uses timestamp descending, then audit ID descending.
AI sessions use last activity descending, then session ID descending.
Message history selects recent insertion IDs and returns them in ascending order.
Delivery history uses insertion ID descending. Analysis uses insertion ID, with severity first where requested.

Stable datasets have no duplicate or skipped rows across pages. Concurrent writes can shift later offset-based pages.
Retention operations retain their existing limits and behavior. Repeated reads now use deterministic tie breakers.
Consumers requesting zero, negative, or oversized read limits must account for normalization.

The provider-neutral suite accepts an isolated fixture factory and uses repository interfaces only.
See [contract checks](../../tests/Wafish.Regression/StorageConformanceChecks.cs) and [verification](../../ARCHIVE.md#archive-tests-wafish-regression-evidence-storage-reliability-readme-md).

## Atomic configuration receipts

`IIdempotentConfigurationSnapshotRepository` extends snapshot storage without changing existing provider requirements.
Receipt reservation and the configuration save must share one transaction and expected-version check.
Duplicate keys throw `ConfigurationReceiptExistsException`. Receipt completion retains the first acknowledgement.
A null acknowledgement means the configuration committed but its original activation outcome is unknown.
Providers without this optional contract reject idempotent configuration applies before writing.

## Capabilities and backup ownership

`IStorageCapabilitiesProvider` reports optional provider support. `AddWafishStorageRequirements` rejects unsupported requirements at startup.
`IStorageBackupProvider` returns an owned backup stream. Dispose `StorageBackup` to release all temporary resources.

See [registration and operations](../../docs/registration-operations-contracts.md) for limits, configuration, and compatibility.

## Atomic change sets

Versioned change sets combine routes, clusters, and plugin bindings in one transaction.
See [change-set contracts](../../docs/configuration-policy-contracts.md) for API examples, revisions, permissions, and recovery.

## Optional operator-view persistence

`IOperatorViewRepository` stores named preferences under opaque authenticated owner hashes.
Existing providers remain source-compatible. Administration reports this feature unavailable when no provider implements the contract.
Implement owner isolation, bounds, unique names, optimistic revisions, default selection transactions, and cancellation.
See [operator-view semantics](../../docs/operator-views.md).

## Managed deployment

See [controller and gateway deployment](../../docs/managed-deployment.md) for enrollment, rollout, recovery, and storage boundaries.

`IVisitorProviderRepository` is an optional contract for scoped, revision-checked provider documents.
It does not change existing storage-provider interfaces.

`IVisitorAccountLinkRepository` optionally adds account snapshots and revision-checked identity changes.
Existing account resolvers retain their original contract.
