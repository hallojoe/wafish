# Wafish.Plugin.Media.S3

[README](README.md) · [GitHub issues](https://github.com/hallojoe/wafish/issues) · [Project index](../../docs/projects.md)

## Intro

The S3 provider reads private objects for the `media` plugin.

```mermaid
flowchart LR
    route["S3 profile"] --> source["Private bucket"]
```

## Real-world example

An operator selects a press bucket. Visitors download published documents through the gateway.

## Real-world value

The host can use workload roles or credential references for compatible storage.

## What it does

- Read metadata and conditional byte ranges.
- Generate method-specific presigned URLs.
- Support HTTPS endpoints and path-style addressing.

## What it does not do

The shared media plugin owns route authorization integration and HTTP delivery.

## Start here

See the [project](Wafish.Plugin.Media.S3.csproj), its [Wafish.Plugin.Media dependency](../Wafish.Plugin.Media/README.md), and the [media configuration guide](../../docs/media.md).
