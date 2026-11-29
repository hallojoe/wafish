# Wafish.Plugin.Media

[README](README.md) · [GitHub issues](https://github.com/hallojoe/wafish/issues) · [Project index](../../docs/projects.md)

## Intro

The route-scoped `media` plugin serves files from named storage sources.

```mermaid
flowchart LR
    route["Media route"] --> source["Configured provider"]
```

## Real-world example

An operator binds a product-image route to a named source. The gateway streams each image after access checks.

## Real-world value

The website keeps stable URLs when its storage provider changes.

## What it does

- Validate route bindings and source names.
- Serve GET, HEAD, conditional requests, and byte ranges.
- Issue short-lived redirects when the binding selects signed delivery.

## What it does not do

Provider packages own cloud SDK clients and storage credentials.

## Start here

See the [project](Wafish.Plugin.Media.csproj), its [Wafish dependency](../Wafish/README.md), and the [media configuration guide](../../docs/media.md).
