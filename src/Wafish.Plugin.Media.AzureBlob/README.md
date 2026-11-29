# Wafish.Plugin.Media.AzureBlob

[README](README.md) · [GitHub issues](https://github.com/hallojoe/wafish/issues) · [Project index](../../docs/projects.md)

## Intro

The Azure Blob provider reads private blobs for the `media` plugin.

```mermaid
flowchart LR
    route["Azure profile"] --> source["Private container"]
```

## Real-world example

An operator selects a product container. A visitor retrieves a product image through the gateway.

## Real-world value

A managed identity grants the gateway scoped access to the container.

## What it does

- Read blob properties and ETag-pinned byte ranges.
- Authenticate with the Azure Identity credential chain.
- Generate read-only user delegation SAS links.

## What it does not do

The shared media plugin owns route bindings and console integration.

## Start here

See the [project](Wafish.Plugin.Media.AzureBlob.csproj), its [Wafish.Plugin.Media dependency](../Wafish.Plugin.Media/README.md), and the [media configuration guide](../../docs/media.md).
