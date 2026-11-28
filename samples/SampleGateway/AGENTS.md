# SampleGateway: agent notes

These instructions apply to this project and its subdirectories.
Read [README.md](README.md) for scope and [GitHub issues](https://github.com/hallojoe/wafish/issues) for proposals.
Proposals do not authorize implementation outside the current user request.

## Source map

- [Program.cs](Program.cs)
- [appsettings.json](appsettings.json)
- [Dockerfile](Dockerfile)
- [appsettings.examples/README.md](appsettings.examples/README.md)

## Boundaries and invariants

- Supply credentials through host configuration; do not add working passwords to source.
- Keep orchestrated port handling separate from standalone Kestrel configuration.
- Preserve loopback binding for the local sample.
- Use the public package extensions instead of duplicating registration internals.

## Repository conventions

- Target .NET 10; SDK selection is in [../../global.json](../../global.json).
- Package versions are centralized in [Directory.Packages.props](../../Directory.Packages.props).
- Do not edit generated `bin`, `obj`, `node_modules`, `coverage`, or `wwwroot` output.
- Follow [security boundaries](../../docs/security.md) when changing access, secrets, or request handling.
- Keep new source and comments in the existing project conventions.

## Verification

Run these commands from the repository root after relevant code changes:

```bash
dotnet build samples/SampleGateway/SampleGateway.csproj -c Release
dotnet run --project tests/Wafish.Regression -c Release
```

The regression projects are executable runners. A nonzero exit code means verification failed.
For changed code, maintain at least 80% coverage and add relevant regression checks.
For documentation-only changes, check links and Mermaid rendering instead of starting services.

## Documentation maintenance

Update the README when behavior or scope changes.
Track future work in [GitHub issues](https://github.com/hallojoe/wafish/issues) until its acceptance checks pass.
Record implementation evidence when completing a plan item.

Run `scripts/check-sample-https.py` for the standalone HTTPS recipe.
Run it with `--image` for the non-root container smoke check. Keep asset verification enabled in container builds.
