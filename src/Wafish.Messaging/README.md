# Wafish.Messaging

[README](README.md) · [GitHub issues](https://github.com/hallojoe/wafish/issues) · [Project index](../../docs/projects.md)

## Intro

Wafish stores website contacts, consent, campaigns, templates, and delivery history.

```mermaid
flowchart LR
    Website --> App[Messaging] --> SQLite
```

## Real-world example

A booking application submits a named template with its booking ID as the retry key.

## Real-world value

A retried request returns the original delivery receipt.

## What it does

- Render immutable text and HTML templates.
- Commit deliveries and pending queue submissions together.
- Serve public signup, confirmation, preferences, and unsubscribe endpoints.

## What it does not do

The host selects a delivery adapter.

## Start here

[Project file](Wafish.Messaging.csproj) · [Messaging guide](../../docs/messaging.md)

Direct project references:

- [Wafish.Plugin.Abstractions](../Wafish.Plugin.Abstractions/README.md)
- [Wafish.Storage.Sqlite](../Wafish.Storage.Sqlite/README.md)
