using System.Collections.Frozen;

namespace Wafish.Plugins;

/// <summary>
/// Distinguishes cumulative counters from measurements of current state.
/// </summary>
public enum PluginStatisticKind { Counter, Gauge }

/// <summary>
/// Explains how to interpret a plugin measurement.
/// </summary>
/// <param name="Unit">The unit of measure, in UCUM notation when available.</param>
/// <param name="Kind">Whether the measurement is a cumulative counter or a current reading.</param>
/// <param name="Reset">The event that resets the cumulative value, when applicable.</param>
/// <param name="Estimated">Whether the measurement is an estimate.</param>
public sealed record PluginStatisticDescriptor(string Unit, PluginStatisticKind Kind, string Reset, bool Estimated = false);

/// <summary>
/// Exposes standard descriptions for plugin counters and resource measurements.
/// </summary>
public static class PluginStatisticDescriptors
{
    public static IReadOnlyDictionary<string, PluginStatisticDescriptor> Standard { get; } = Create();

    /// <summary>
    /// Returns standard descriptions for the statistics that the plugin reports.
    /// </summary>
    /// <param name="statistics">The reported statistic names and values to match against the standard descriptions.</param>
    public static IReadOnlyDictionary<string, PluginStatisticDescriptor> Describe(IReadOnlyDictionary<string, long> statistics)
        => statistics.Keys.Where(Standard.ContainsKey).ToFrozenDictionary(key => key, key => Standard[key], StringComparer.Ordinal);

    /// <summary>
    /// Builds the standard units and reset rules for gateway plugin statistics.
    /// </summary>
    private static IReadOnlyDictionary<string, PluginStatisticDescriptor> Create()
    {
        var descriptors = new Dictionary<string, PluginStatisticDescriptor>(StringComparer.Ordinal);

        foreach (var name in new[] { "submittedEntries", "writtenEntries", "droppedEntries", "failures", "quotaDiscardedBodies", "quotaDiscardedMetadata" })
        {
            descriptors[name] = new("{count}", PluginStatisticKind.Counter, "Owning store or service recreation; process restart.");
        }

        foreach (var name in new[] { "pendingEntries", "clusterCount", "partitionCount", "activeConnections", "entries" })
        {
            descriptors[name] = new("{count}", PluginStatisticKind.Gauge, "Current value; no cumulative reset.");
        }

        descriptors["memoryBytes"] = new("By", PluginStatisticKind.Gauge, "Current value; no cumulative reset.", Estimated: true);
        descriptors["quotaMetadataBytes"] = new("By", PluginStatisticKind.Gauge, "Last committed quota write; writer recreation.", Estimated: true);
        descriptors["quotaBodyBytes"] = new("By", PluginStatisticKind.Gauge, "Last committed quota write; writer recreation.", Estimated: true);
        descriptors["durationMicroseconds"] = new("us", PluginStatisticKind.Counter, "Owning store recreation; process restart.");
        return descriptors.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
