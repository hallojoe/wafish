using System.Collections.Frozen;

namespace Wafish.Plugins;

/// <summary>
/// Minimum supported contract version for a named host capability. Versions start at one.
/// </summary>
/// <param name="Name">The host contract the plugin requires.</param>
/// <param name="MinimumVersion">The oldest version of the host contract the plugin supports.</param>
public sealed record PluginHostCapabilityRequirement(string Name, int MinimumVersion = 1);

/// <summary>
/// Capabilities implemented by this runtime version. Version increments preserve earlier capability contracts.
/// </summary>
public static class PluginHostCapabilities
{
    public static IReadOnlyDictionary<string, int> Versions { get; } = new Dictionary<string, int>
    {
        ["wafish.runtime"] = 1,
        ["wafish.claims-transform"] = 2,
        ["wafish.route-authorization"] = 1,
        ["wafish.external-login"] = 1,
        ["wafish.request-aggregation"] = 4,
        ["wafish.media"] = 1,
        ["wafish.redirect-endpoint"] = 1,
        ["wafish.proxy-pipeline"] = 1,
        ["wafish.resource-lifecycle"] = 1
    }.ToFrozenDictionary(StringComparer.Ordinal);
}
