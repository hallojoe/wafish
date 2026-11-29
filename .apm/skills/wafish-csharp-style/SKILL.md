---
name: wafish-csharp-style
description: Write, format, or review Wafish C# code using repository conventions for braces, spacing, declarations, and local type inference.
---

# Style Wafish C# code

Use [wafish-csharp-commenting](../wafish-csharp-commenting/SKILL.md) when writing or reviewing XML documentation or inline comments.

- Use four spaces per indentation level. Put each opening and closing block brace on its own line. Put one statement on each line.
- Use braces for every statement body that permits them, including single statements and early returns.
  This applies to conditionals, loops, `using` statements, `lock`, and `fixed`.
  Keep `else if` together and put braces around each branch body.
- Use blank lines between members and between distinct steps in a method. Keep related declarations and operations together.
- Prefer file-scoped namespaces for files with one namespace. Keep existing names, access modifiers, and member order during formatting work.
- Use `var` for initialized locals when inference preserves the intended type and binding. Keep explicit types for target-typed `new()`, collection expressions without a cast, and `stackalloc` assigned to a span. Keep explicit types when a conversion or interface type is intentional.
- Use expression bodies for simple members. Use a block when the code has distinct steps or needs an inline explanation.
- Format the code in scope. Preserve behavior and skip generated C# files.

```csharp
var bindings = GetBindings();
if (bindings.Count == 0)
{
    return;
}

foreach (var binding in bindings)
{
    ApplyBinding(binding);
}
```

See `src/Wafish.Plugin.Cache/ResponseCacheMiddleware.cs` for braced guard clauses and `src/Wafish/Services/GatewayPublicationCoordinator.cs` for member layout.
