namespace Wafish.Plugins;

/// <summary>
/// Provides plugin manifests independently of runtime plugin activation.
/// A future plugin.json scanner can implement this contract without loading plugin assemblies.
/// </summary>
public interface IPluginManifestCatalog
{
    /// <summary>
    /// Lists the available plugin manifests for discovery and validation.
    /// </summary>
    IReadOnlyList<PluginManifest> GetAllManifests();

    /// <summary>
    /// Finds the manifest for the given plugin ID.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    PluginManifest? GetManifest(string pluginId);
}

/// <summary>
/// Registration status for external (AssemblyLoadContext) plugins.
/// </summary>
public enum ExternalPluginRegistrationStatus
{
    Discovered,
    Loaded,
    LoadFailed,
    InvalidManifest,
    DependencyUnsatisfied,
    Disabled,
    UnloadPending,
    Unloaded
}

/// <summary>
/// Confirmed result of plugin state validation or persistence.
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<PluginStateChangeStatus>))]
public enum PluginStateChangeStatus { Applied, ValidationRejected, StorageFailed }

/// <summary>
/// Result of a plugin state change operation.
/// </summary>
/// <param name="Succeeded">Whether validation or the state change succeeded.</param>
/// <param name="Error">The reason validation or the state change failed, if available.</param>
public sealed record PluginStateChangeResult(bool Succeeded, string? Error = null)
{
    public PluginStateChangeStatus Status { get; init; } = Succeeded ? PluginStateChangeStatus.Applied : PluginStateChangeStatus.ValidationRejected;
    public static PluginStateChangeResult Success { get; } = new(true);
}

/// <summary>
/// Runtime state snapshot for a plugin.
/// </summary>
/// <param name="Manifest">The plugin metadata that describes its configuration and requirements.</param>
/// <param name="Enabled">Whether the plugin is enabled in the gateway.</param>
/// <param name="IsBuiltIn">Whether the plugin ships with the gateway.</param>
/// <param name="MissingDependencies">The required plugins or versions that are unavailable.</param>
/// <param name="BindingTargets">The routes or clusters that reference this plugin.</param>
/// <param name="Health">The reported health of the plugin.</param>
/// <param name="RegistrationStatus">The load status of an external plugin, if available.</param>
/// <param name="RegistrationError">The reason external plugin registration failed, if available.</param>
/// <param name="EnabledAt">The time the plugin became enabled, if recorded.</param>
public sealed record PluginRuntimeState(
    PluginManifest Manifest,
    bool Enabled,
    bool IsBuiltIn,
    IReadOnlyList<string> MissingDependencies,
    IReadOnlyList<string> BindingTargets,
    string Health,
    ExternalPluginRegistrationStatus? RegistrationStatus = null,
    string? RegistrationError = null,
    DateTimeOffset? EnabledAt = null);

/// <summary>
/// Manages gateway plugins lifecycle: discovery, configuration, and pipeline integration.
/// </summary>
public interface IGatewayPluginManager : IPluginManifestCatalog
{
    /// <summary>
    /// Get all registered runtime plugins.
    /// </summary>
    IReadOnlyList<IGatewayPlugin> GetAllPlugins();

    /// <summary>
    /// Get a plugin by its ID.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    IGatewayPlugin? GetPlugin(string pluginId);

    /// <summary>
    /// Check if a plugin is enabled.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    bool IsPluginEnabled(string pluginId);

    /// <summary>
    /// Validate an enable or disable operation without changing state.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="enabled">Whether the caller wants to enable the selected plugin.</param>
    PluginStateChangeResult ValidatePluginStateChange(string pluginId, bool enabled);

    /// <summary>
    /// Enable or disable a plugin after dependency and binding safety checks.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="enabled">Whether the caller wants to enable the selected plugin.</param>
    PluginStateChangeResult SetPluginEnabled(string pluginId, bool enabled);

    /// <summary>
    /// Returns runtime state, dependencies, bindings and resource declarations for all manifests.
    /// </summary>
    IReadOnlyList<PluginRuntimeState> GetPluginStates();

    /// <summary>
    /// Save current plugin states to persistent storage.
    /// </summary>
    void SaveState();

    /// <summary>
    /// Install an external plugin from a source directory.
    /// </summary>
    /// <param name="sourceDirectory">The directory that contains the external plugin package.</param>
    PluginStateChangeResult InstallPlugin(string sourceDirectory);

    /// <summary>
    /// Uninstall an external plugin (must be disabled and unbound).
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    PluginStateChangeResult UninstallPlugin(string pluginId);

    /// <summary>
    /// Upgrade an external plugin from a source directory.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="sourceDirectory">The directory that contains the external plugin package.</param>
    PluginStateChangeResult UpgradePlugin(string pluginId, string sourceDirectory);
}
