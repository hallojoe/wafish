using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Wafish.Services;

namespace Wafish.Plugin.Aggregation;

public sealed record AggregateInput(string Name, string Child, string Pointer);
public sealed record AggregateSelection(string Child, string Pointer = "");
public sealed record CompiledAggregateNode(ImmutableArray<int> Dependencies, ImmutableArray<AggregateInput> Inputs, bool Optional);
public sealed record CompiledAggregateGraph(ImmutableArray<CompiledAggregateNode> Nodes, ImmutableArray<ImmutableArray<int>> Levels,
    bool AllowPartial, ImmutableDictionary<string, AggregateSelection> Composition, string? Composer);

/// <summary>Register thread-safe singleton composers. Configuration selects only an existing registered name.</summary>
public interface IAggregateComposer
{
    string Name { get; }
    ValueTask<JsonElement> ComposeAsync(IReadOnlyDictionary<string, JsonElement> results, CancellationToken cancellationToken);
}

public static partial class AggregationGraphCompiler
{
    [GeneratedRegex(@"\{result\.([A-Za-z0-9_-]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex ResultTokens();
    [GeneratedRegex(@"\{(route|query|result)\.([A-Za-z0-9_-]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex AllTokens();

    internal static string ValidateTemplate(string template, AggregateInput[]? inputs)
    {
        inputs ??= [];
        if (template is not { Length: >= 1 and <= 4096 } || inputs is not { Length: <= 32 }) throw new ArgumentException("Invalid graph inputs or template.");
        foreach (Match token in ResultTokens().Matches(template))
            if (!inputs.Any(input => input?.Name == token.Groups[1].Value)) throw new ArgumentException("Unknown result input.");
        return ResultTokens().Replace(template, "value");
    }

    internal static CompiledAggregateGraph Compile(AggregationOptions options)
    {
        if (4L * options.Children.Length * options.MaxChildBytes + 2L * options.MaxCombinedBytes > AggregationAdmission.MaxBufferBytes)
            throw new ArgumentException("Aggregate graph buffers exceed the process admission budget.");
        var names = options.Children.Select((child, index) => (child.Name, index)).ToDictionary(p => p.Name, p => p.index, StringComparer.Ordinal);
        var nodes = ImmutableArray.CreateBuilder<CompiledAggregateNode>();
        foreach (var child in options.Children)
        {
            var dependsOn = child.DependsOn ?? [];
            var inputs = child.Inputs ?? [];
            if (dependsOn.Length > 8 || inputs.Length > 32 ||
                dependsOn.Distinct(StringComparer.Ordinal).Count() != dependsOn.Length ||
                inputs.Any(input => input == null || !AggregationCompiler.Name(input.Name) || !names.ContainsKey(input.Child) || !ValidPointer(input.Pointer)) ||
                inputs.Select(input => input.Name).Distinct(StringComparer.Ordinal).Count() != inputs.Length)
                throw new ArgumentException("Invalid aggregate dependencies or result inputs.");
            var dependencies = dependsOn.Concat(inputs.Select(input => input.Child)).Distinct(StringComparer.Ordinal).ToArray();
            if (dependencies.Any(name => !names.ContainsKey(name) || name == child.Name)) throw new ArgumentException("Unknown or self-referencing dependency.");
            nodes.Add(new(dependencies.Select(name => names[name]).ToImmutableArray(), inputs.ToImmutableArray(), child.Optional));
        }
        var pending = Enumerable.Range(0, nodes.Count).ToHashSet();
        var complete = new HashSet<int>();
        var levels = ImmutableArray.CreateBuilder<ImmutableArray<int>>();
        while (pending.Count > 0)
        {
            var ready = pending.Where(index => nodes[index].Dependencies.All(complete.Contains)).Order().ToImmutableArray();
            if (ready.Length == 0) throw new ArgumentException("Aggregate dependencies contain a cycle.");
            levels.Add(ready); complete.UnionWith(ready); pending.ExceptWith(ready);
        }
        var composition = options.Composition ?? [];
        if (composition.Count > 32 || composition.Any(p => !AggregationCompiler.Name(p.Key) || p.Value == null ||
                !names.ContainsKey(p.Value.Child) || !ValidPointer(p.Value.Pointer)) ||
            options.Composer != null && (!AggregationCompiler.Name(options.Composer) || composition.Count > 0))
            throw new ArgumentException("Invalid aggregate composition.");
        return new(nodes.ToImmutable(), levels.ToImmutable(), options.AllowPartial, composition.ToImmutableDictionary(StringComparer.Ordinal), options.Composer);
    }

    internal static InternalRouteCall Resolve(CompiledAggregateChild child, CompiledAggregateNode node, HttpContext parent, IReadOnlyDictionary<string, JsonElement> results)
    {
        string Expand(string template, bool path) => AllTokens().Replace(template, match =>
        {
            if (match.Groups[1].Value != "result") return AggregationCompiler.Expand(match.Value, parent, path);
            var input = node.Inputs.Single(input => input.Name == match.Groups[2].Value);
            if (!results.TryGetValue(input.Child, out var body)) throw new InternalRouteException(502, "dependency_failed");
            var value = Select(body, input.Pointer);
            var text = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString()!,
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
                _ => throw new InternalRouteException(502, "invalid_result_input")
            };
            if (text.Length is 0 or > 4096 || text.Any(char.IsControl) || path && (text is "." or ".." || text.IndexOfAny(['/','\\','%']) >= 0))
                throw new InternalRouteException(502, "invalid_result_input");
            return path ? Uri.EscapeDataString(text) : text;
        });
        var path = Expand(child.Path, true);
        var query = QueryString.Create(child.Query.Select(q => new KeyValuePair<string, string?>(q.Name, Expand(q.Value, false)))).Value ?? "";
        if (path.Length > 8192 || query.Length > 8192) throw new InternalRouteException(400, "aggregate_input_limit");
        return new(child.RouteUid, path, query, child.ForwardHeaders);
    }

    private static bool ValidPointer(string pointer)
    {
        if (pointer == null || pointer.Length > 1024 || pointer.Any(char.IsControl) || pointer.Length > 0 && pointer[0] != '/') return false;
        for (var i = 0; i < pointer.Length; i++)
            if (pointer[i] == '~' && (++i >= pointer.Length || pointer[i] is not ('0' or '1'))) return false;
        return true;
    }

    internal static JsonElement Select(JsonElement value, string pointer)
    {
        if (pointer.Length == 0) return value;
        foreach (var token in pointer[1..].Split('/'))
        {
            var key = token.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var property)) value = property;
            else if (value.ValueKind == JsonValueKind.Array && int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
                     index >= 0 && index < value.GetArrayLength() && key == index.ToString(CultureInfo.InvariantCulture)) value = value[index];
            else throw new InternalRouteException(502, "result_pointer_missing");
        }
        return value;
    }
}
