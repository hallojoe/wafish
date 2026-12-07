# Wafish.Client: agent notes

These instructions apply to this project and its subdirectories.
Read [README.md](README.md) for scope and [GitHub issues](https://github.com/hallojoe/wafish/issues) for proposals.
Proposals do not authorize implementation outside the current user request.

## Source map

- [Extensions/WafishClientServiceCollectionExtensions.cs](Extensions/WafishClientServiceCollectionExtensions.cs)
- [Services/GatewayAutoRegistrationClient.cs](Services/GatewayAutoRegistrationClient.cs)
- [Services/GatewayRegistrationHostedService.cs](Services/GatewayRegistrationHostedService.cs)
- [Models/GatewayRegistrationOptions.cs](Models/GatewayRegistrationOptions.cs)

## Boundaries and invariants

- Preserve structured outcomes and unknown commit state. Propagate caller cancellation through mutation wrappers.

- Do not add YARP or administration dependencies.
- Preserve InstanceId when registering, sending heartbeats, and unregistering.
- Use explicit GrpcUrl when the gateway exposes a separate gRPC listener.
- Do not disable certificate validation to support development environments.

## Repository conventions

- Target .NET 10 and .NET 11; SDK selection is in [../../global.json](../../global.json).
- Package versions are centralized in [Directory.Packages.props](../../Directory.Packages.props).
- Do not edit generated `bin`, `obj`, `node_modules`, `coverage`, or `wwwroot` output.
- Follow [security boundaries](../../docs/security.md) when changing access, secrets, or request handling.
- Keep new source and comments in the existing project conventions.

## Verification

Run these commands from the repository root after relevant code changes:

```bash
dotnet build src/Wafish.Client/Wafish.Client.csproj -c Release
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

Run `--group need-six` for ordered failover. Preserve ownership after lost replies and cancellation until release is confirmed.
