---
name: wafish-csharp-commenting
description: Write or review XML documentation and inline comments in Wafish C# source. Use for new or changed types, methods, parameters, and implementation comments.
---

# Comment Wafish C# code

Use short, direct sentences and established Wafish terms. Explain the purpose so a developer new to the project can follow the code.

## XML documentation

- Give each class, interface, record, and struct a summary that explains its role. Document a partial type on its main declaration.
- Give each method and constructor a summary that explains its purpose or effect. Put `<summary>`, its text, and `</summary>` on separate `///` lines.
- Document each parameter in declaration order with `<param name="...">`. Cover optional parameters and primary constructor parameters. Explain what the caller supplies, how the input is used, or what an `out` parameter receives.
- Use `<inheritdoc/>` when an implemented interface method or overridden base method already documents the contract. Put implementation-specific details in `<remarks>` when callers need them. Use an explicit `cref` if the inherited source is ambiguous.

```csharp
/// <summary>
/// Returns whether bindings for the specified plugin may enter a gateway snapshot.
/// </summary>
/// <param name="pluginId">The unique ID of the gateway plugin.</param>
bool IsPluginEnabled(string pluginId);
```

## Inline comments

- Put `//` immediately above the code it explains. Explain a reason, invariant, or ordering constraint that the code cannot express clearly.
- For example, explain why a request keeps a lease during retirement or why persistence must finish before activation.
- Let clear names and control flow explain routine work. Remove stale comments when you change the behavior they describe.

See `src/Wafish/Services/IGatewaySnapshotCompiler.cs` for interface documentation and `src/Wafish.Plugin.Cache/ResponseCacheMiddleware.cs` for inline comments.
