# Wafish.Administration: agent notes

These instructions apply to this project and its subdirectories.
Read [README.md](README.md) for scope and [GitHub issues](https://github.com/hallojoe/wafish/issues) for proposals.
Proposals do not authorize implementation outside the current user request.

## Source map

- [AdministrationServiceCollectionExtensions.cs](AdministrationServiceCollectionExtensions.cs)
- [AdministrationEndpointRouteBuilderExtensions.cs](AdministrationEndpointRouteBuilderExtensions.cs)
- [AdministrationFeatures.cs](AdministrationFeatures.cs)
- [Modules/Dashboard/Controllers/PluginBindingsController.cs](Modules/Dashboard/Controllers/PluginBindingsController.cs)

## Boundaries and invariants

- Enforce operation permissions after authentication on controllers, hubs, AI tools, and MCP requests.

- Configuration mutation errors use numeric HTTP status and named outcome fields. Preserve endpoint data and nullable revisions.

- Use the same controller scope for route prefixes and authorization. Revoke sessions only after successful security-state writes.

- Keep namespace-based authorization checks aligned with controller namespaces. Await configuration refresh after plugin mutations.

- Keep notification event accounting complete across overflow, cancellation, delivery, suppression, and shutdown.

- Preserve authentication on protected administration routes and hubs. Keep login endpoints available for authentication.
- Keep AI and MCP registration explicit; configuration alone must not activate them.
- Preserve current response envelopes unless a migration is documented.
- Wait for persistence and publication before reporting a successful mutation.

## Repository conventions

- Target .NET 10 and .NET 11; SDK selection is in [../../global.json](../../global.json).
- Package versions are centralized in [Directory.Packages.props](../../Directory.Packages.props).
- Do not edit generated `bin`, `obj`, `node_modules`, `coverage`, or `wwwroot` output.
- Follow [security boundaries](../../docs/security.md) when changing access, secrets, or request handling.
- Keep new source and comments in the existing project conventions.

## Verification

Run these commands from the repository root after relevant code changes:

```bash
dotnet build src/Wafish.Administration/Wafish.Administration.csproj -c Release
dotnet run --project tests/Wafish.Administration.Regression -c Release
dotnet run --project tests/Wafish.Regression -c Release
```

The regression projects are executable runners. A nonzero exit code means verification failed.
For changed code, maintain at least 80% coverage and add relevant regression checks.
For documentation-only changes, check links and Mermaid rendering instead of starting services.

## Documentation maintenance

Update the README when behavior or scope changes.
Track future work in [GitHub issues](https://github.com/hallojoe/wafish/issues) until its acceptance checks pass.
Record implementation evidence when completing a plan item.

Preserve the [R19–R28 contracts](../../docs/registration-operations-contracts.md) when changing registration or operational controls.
Run the `--group need-seven` regression checks for these contracts.

Preserve atomic change-set receipts and both expected revisions. Run `--group need-six` for combined mutations.
