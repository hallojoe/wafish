# Wafish.Plugin.CircuitBreaker: agent notes

These instructions apply to this project and its subdirectories.
Read [README.md](README.md) for scope and [GitHub issues](https://github.com/hallojoe/wafish/issues) for proposals.
Proposals do not authorize implementation outside the current user request.

## Source map

- [CircuitBreakerPlugin.cs](CircuitBreakerPlugin.cs)
- [Middleware/CircuitBreakerMiddleware.cs](Middleware/CircuitBreakerMiddleware.cs)
- [Services/CircuitBreakerWarmupService.cs](Services/CircuitBreakerWarmupService.cs)
- [Controllers/CircuitBreakerController.cs](Controllers/CircuitBreakerController.cs)

## Boundaries and invariants

- Bindings are cluster-scoped; state is destination-specific.
- Preserve locking around circuit transitions and half-open probe limits.
- Coordinate destination eligibility with the runtime destination coordinator.
- Keep stable cluster and destination identities in persisted state.

## Repository conventions

- Target .NET 10 and .NET 11; SDK selection is in [../../global.json](../../global.json).
- Package versions are centralized in [Directory.Packages.props](../../Directory.Packages.props).
- Do not edit generated `bin`, `obj`, `node_modules`, `coverage`, or `wwwroot` output.
- Follow [security boundaries](../../docs/security.md) when changing access, secrets, or request handling.
- Keep new source and comments in the existing project conventions.

## Verification

Run these commands from the repository root after relevant code changes:

```bash
dotnet build src/Wafish.Plugin.CircuitBreaker/Wafish.Plugin.CircuitBreaker.csproj -c Release
dotnet run --project tests/Wafish.Regression -c Release
```

The regression projects are executable runners. A nonzero exit code means verification failed.
For changed code, maintain at least 80% coverage and add relevant regression checks.
For documentation-only changes, check links and Mermaid rendering instead of starting services.

## Documentation maintenance

Update the README when behavior or scope changes.
Track future work in [GitHub issues](https://github.com/hallojoe/wafish/issues) until its acceptance checks pass.
Record implementation evidence when completing a plan item.

Sample recovery jitter once per opening. Run `--group need-six` for bounded monotonic recovery deadlines.

Maintenance must remain separate from failure statistics. Recheck actual probe ownership before forwarding a maintenance probe.
