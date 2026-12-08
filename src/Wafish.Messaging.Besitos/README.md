# Wafish.Messaging.Besitos

[README](README.md) · [GitHub issues](https://github.com/hallojoe/wafish/issues) · [Project index](../../docs/projects.md)

## Intro

Besitos runs independent transactional and bulk workers using PostgreSQL.

```mermaid
flowchart LR
    Outbox --> PostgreSQL --> Worker --> SMTP
```

## Real-world example

A worker restarts after SMTP acceptance. Its recipient journal prevents another submission.

## Real-world value

Operators can inspect uncertain attempts before deciding whether to retry.

## What it does

- Publish bounded batches containing delivery identifiers.
- Apply website SMTP profiles and sign marketing headers.
- Record acceptance, rejection, and uncertain outcomes.

## What it does not do

The SMTP provider controls final delivery.

## Start here

[Project file](Wafish.Messaging.Besitos.csproj) · [Messaging guide](../../docs/messaging.md)

Direct project references:

- [Wafish.Messaging](../Wafish.Messaging/README.md)
