# Wafish.Messaging.Administration

[README](README.md) · [GitHub issues](https://github.com/hallojoe/wafish/issues) · [Project index](../../docs/projects.md)

## Intro

This package maps the website messaging workspace under the configured administration prefix.

```mermaid
flowchart LR
    Console --> Authorization --> Messaging
```

## Real-world example

An operator selects a website, configures its sender, and schedules a newsletter.

## Real-world value

The same administration policies protect setup, test sends, and delivery review.

## What it does

- Authorize reads, configuration writes, and credential operations.
- Scope each operation and query to a configured website.
- Expose campaign counts and audited SMTP reconciliation.

## What it does not do

The host maps the React console separately.

## Start here

[Project file](Wafish.Messaging.Administration.csproj) · [Messaging guide](../../docs/messaging.md)

Direct project references:

- [Wafish.Administration](../Wafish.Administration/README.md)
- [Wafish.Messaging](../Wafish.Messaging/README.md)
