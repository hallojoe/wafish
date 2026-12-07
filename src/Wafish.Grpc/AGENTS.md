# Wafish.Grpc: agent notes

These instructions apply to this project and its subdirectories.
Read [README.md](README.md) for scope and [GitHub issues](https://github.com/hallojoe/wafish/issues) for proposals.
Proposals do not authorize implementation outside the current user request.

## Source map

- [Protos/GatewayRegistry.proto](Protos/GatewayRegistry.proto)
- [Wafish.Grpc.csproj](Wafish.Grpc.csproj)

## Boundaries and invariants

- Run `--contracts` after protocol changes. Preserve optional field presence and the fixed wire fixtures.

- Pass RPC cancellation to precommit configuration work. Do not abandon an in-progress storage commit.

- Keep the generated C# namespace `Wafish.GatewayRegistry` aligned with Client and core consumers.

- Edit the proto source, not generated files under obj.
- Never reuse a removed field number; reserve it when removing a field.
- Check both Client and core service consumers after protocol changes.
- Keep transport messages separate from storage entities.

## Repository conventions

- Target .NET 10 and .NET 11; SDK selection is in [../../global.json](../../global.json).
- Package versions are centralized in [Directory.Packages.props](../../Directory.Packages.props).
- Do not edit generated `bin`, `obj`, `node_modules`, `coverage`, or `wwwroot` output.
- Follow [security boundaries](../../docs/security.md) when changing access, secrets, or request handling.
- Keep new source and comments in the existing project conventions.

## Verification

Run these commands from the repository root after relevant code changes:

```bash
dotnet build src/Wafish.Grpc/Wafish.Grpc.csproj -c Release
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
