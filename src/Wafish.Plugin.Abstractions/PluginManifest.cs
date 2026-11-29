using System.Text.Json.Serialization;

namespace Wafish.Plugins;

/// <summary>
/// Static metadata describing a gateway plugin without activating its runtime implementation.
/// </summary>
/// <param name="Id">The stable identifier used in bindings and dependencies.</param>
/// <param name="Name">The display name shown to gateway operators.</param>
/// <param name="Version">The plugin version used to check dependency compatibility.</param>
/// <param name="Scopes">The route or cluster scopes this plugin can bind to.</param>
/// <param name="Capabilities">The host integration points this plugin uses.</param>
/// <param name="Order">The order used to position this plugin in the pipeline.</param>
/// <param name="Resources">The resources the plugin can use when it is active.</param>
/// <param name="Schemas">The available versions of the plugin configuration schema.</param>
/// <param name="Description">A short description of the plugin for operators.</param>
public sealed record PluginManifest(
    string Id,
    string Name,
    string Version,
    IReadOnlyList<PluginScope> Scopes,
    IReadOnlyList<PluginCapability> Capabilities,
    int Order,
    PluginResourceRequirements Resources,
    IReadOnlyList<PluginSchemaReference> Schemas,
    string Description = "")
{
    /// <summary>
    /// Enabled plugins that must execute after this plugin. Missing targets are invalid.
    /// </summary>
    public IReadOnlyList<string> Before { get; init; } = [];
    /// <summary>
    /// Enabled plugins that must execute before this plugin. Missing targets are invalid.
    /// </summary>
    public IReadOnlyList<string> After { get; init; } = [];
    /// <summary>
    /// Host contracts checked before plugin construction and service registration.
    /// </summary>
    public IReadOnlyList<PluginHostCapabilityRequirement> RequiredHostCapabilities { get; init; } = [];

    /// <summary>
    /// Other plugins that must be enabled before this plugin can be enabled.
    /// </summary>
    public IReadOnlyList<PluginDependency> Dependencies { get; init; } = [];

    /// <summary>
    /// Entry assembly path relative to plugin.json for an external plugin.
    /// </summary>
    public string? EntryAssembly { get; init; }

    /// <summary>
    /// Assembly-qualified or full type name implementing <see cref="IGatewayPlugin"/>.
    /// </summary>
    public string? EntryType { get; init; }
}

/// <summary>
/// A versioned dependency on another installed plugin.
/// </summary>
/// <param name="PluginId">The unique ID of the gateway plugin.</param>
/// <param name="MinimumVersion">The oldest version of the dependency that this plugin supports.</param>
public sealed record PluginDependency(string PluginId, string? MinimumVersion = null);

/// <summary>
/// Target types to which a plugin configuration can be bound.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PluginScope
{
    Route,
    Cluster
}

/// <summary>
/// Host integration points used by a plugin.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PluginCapability
{
    RequestMiddleware,
    ProxyPipeline,
    Dashboard,
    BackgroundService
}

/// <summary>
/// Resources a plugin may consume while active.
/// </summary>
/// <param name="RequestMiddleware">Whether the plugin uses request middleware.</param>
/// <param name="BackgroundServices">Whether the plugin runs background services.</param>
/// <param name="Database">Whether the plugin needs database access.</param>
/// <param name="NetworkConnections">Whether the plugin opens network connections.</param>
public sealed record PluginResourceRequirements(
    bool RequestMiddleware = false,
    bool BackgroundServices = false,
    bool Database = false,
    bool NetworkConnections = false);

/// <summary>
/// Reference to a versioned configuration schema supplied by a plugin.
/// </summary>
/// <param name="Version">The version number of this configuration schema.</param>
/// <param name="Reference">The location or identifier of the configuration schema.</param>
/// <param name="ConfigJsonSchema">The JSON schema document used to validate plugin settings.</param>
public sealed record PluginSchemaReference(
    int Version,
    string Reference,
    string ConfigJsonSchema = "{}");

/// <summary>
/// Transforms persisted plugin configuration between two adjacent schema versions.
/// </summary>
public interface IPluginConfigurationMigrator
{
    string PluginId { get; }
    int FromVersion { get; }
    int ToVersion { get; }

    /// <summary>
    /// Attempts to migrate and reports whether it succeeds.
    /// </summary>
    /// <param name="configJson">The plugin configuration JSON in the source schema version.</param>
    /// <param name="migratedConfigJson">Receives the migrated config JSON when the operation succeeds.</param>
    /// <param name="error">Receives the reason the operation failed.</param>
    bool TryMigrate(string configJson, out string migratedConfigJson, out string error);
}

/// <summary>
/// Service that coordinates plugin configuration migrations.
/// </summary>
public interface IPluginConfigurationMigrationService
{
    /// <summary>
    /// Attempts to migrate and reports whether it succeeds.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="fromVersion">The schema version of the supplied configuration.</param>
    /// <param name="toVersion">The schema version required for the result.</param>
    /// <param name="configJson">The plugin configuration JSON in the source schema version.</param>
    /// <param name="migratedConfigJson">Receives the migrated config JSON when the operation succeeds.</param>
    /// <param name="error">Receives the reason the operation failed.</param>
    bool TryMigrate(string pluginId, int fromVersion, int toVersion, string configJson, out string migratedConfigJson, out string error);
}
