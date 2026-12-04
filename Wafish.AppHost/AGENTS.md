# Wafish.AppHost: agent notes

These instructions apply to this project and its subdirectories.
Read [README.md](README.md) for scope and [GitHub issues](https://github.com/hallojoe/wafish/issues) for proposals.
Proposals do not authorize implementation outside the current user request.

## Source map

- [AppHost.cs](AppHost.cs)
- [SonarQubeResources.cs](SonarQubeResources.cs)
- [SonarQubeHealthCheck.cs](SonarQubeHealthCheck.cs)
- [Wafish.AppHost.csproj](Wafish.AppHost.csproj)

## Boundaries and invariants

- Use Aspire CLI commands for lifecycle changes.
- Preserve separate HTTP and HTTP/2 endpoints and stable backend instance identities.
- The meetup profile uses Redis for visitor sessions. Keep Redis, the second gateway, and SonarQube opt-in for the lightweight gateway profile.
- Keep generated secrets out of committed files and diagnostic output.
- Do not remove data volumes to fix a routine startup failure.

## Repository conventions

- Target .NET 10; SDK selection is in [../global.json](../global.json).
- Package versions are centralized in [Directory.Packages.props](../Directory.Packages.props).
- Do not edit generated `bin`, `obj`, `node_modules`, `coverage`, or `wwwroot` output.
- Follow [security boundaries](../docs/security.md) when changing access, secrets, or request handling.
- Keep new source and comments in the existing project conventions.

## Verification

Run these commands from the repository root after relevant code changes:

```bash
dotnet build Wafish.AppHost/Wafish.AppHost.csproj -c Release
dotnet build Wafish.slnx -c Release
```

The regression projects are executable runners. A nonzero exit code means verification failed.
For changed code, maintain at least 80% coverage and add relevant regression checks.
For documentation-only changes, check links and Mermaid rendering instead of starting services.

## Documentation maintenance

Update the README when behavior or scope changes.
Track future work in [GitHub issues](https://github.com/hallojoe/wafish/issues) until its acceptance checks pass.
Record implementation evidence when completing a plan item.

Keep topology identifiers in database paths, generated parameter names, and optional volume names.
Preserve explicit legacy compatibility and the exclusive directory lease.
Run `scripts/check-topology.py` only when this AppHost is stopped. It owns its temporary topology.
