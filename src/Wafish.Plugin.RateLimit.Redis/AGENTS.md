# Wafish.Plugin.RateLimit.Redis: agent notes

These instructions apply to this project and its subdirectories.
Read [README.md](README.md) for scope and [GitHub issues](https://github.com/hallojoe/wafish/issues) for proposals.
Proposals do not authorize implementation outside the current user request.

## Source map

- [RedisRateLimitPlugin.cs](RedisRateLimitPlugin.cs)
- [RedisLuaRateLimitStore.cs](RedisLuaRateLimitStore.cs)
- [IDistributedRateLimitStore.cs](IDistributedRateLimitStore.cs)
- [Middleware/RedisRateLimitMiddleware.cs](Middleware/RedisRateLimitMiddleware.cs)

## Boundaries and invariants

- Failed connection tasks need bounded backoff and one replacement owner. Cancellation must not abandon shared creation.
- Test deployment prefixes through the middleware and live Redis counters.

- Keep FailClosed as the default outage behavior.
- Apply the configured outage policy explicitly. Never bypass fail-closed errors.
- Keep connection secrets out of logs, examples, and diagnostic responses.
- Preserve atomic counter updates and bounded key expiry.

## Repository conventions

- Target .NET 10 and .NET 11; SDK selection is in [../../global.json](../../global.json).
- Package versions are centralized in [Directory.Packages.props](../../Directory.Packages.props).
- Do not edit generated `bin`, `obj`, `node_modules`, `coverage`, or `wwwroot` output.
- Follow [security boundaries](../../docs/security.md) when changing access, secrets, or request handling.
- Keep new source and comments in the existing project conventions.

## Verification

Run these commands from the repository root after relevant code changes:

```bash
dotnet build src/Wafish.Plugin.RateLimit.Redis/Wafish.Plugin.RateLimit.Redis.csproj -c Release
dotnet run --project tests/Wafish.Regression -c Release
```

The regression projects are executable runners. A nonzero exit code means verification failed.
For changed code, maintain at least 80% coverage and add relevant regression checks.
For documentation-only changes, check links and Mermaid rendering instead of starting services.

## Documentation maintenance

Update the README when behavior or scope changes.
Track future work in [GitHub issues](https://github.com/hallojoe/wafish/issues) until its acceptance checks pass.
Record implementation evidence when completing a plan item.
