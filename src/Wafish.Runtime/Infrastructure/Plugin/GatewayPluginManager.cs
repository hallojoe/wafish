using System.Collections.Frozen;
using System.Text.Json;
using Wafish.Plugins;
using Wafish.Services;
using Wafish.Storage;
using Wafish.Storage.Entities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;

namespace Wafish.Dashboard.Infrastructure.Plugin;

/// <summary>
/// Default implementation of <see cref="IGatewayPluginManager"/>.
/// </summary>
public class GatewayPluginManager : IGatewayPluginManager, IPluginActivationState
{
    private readonly Dictionary<string, IGatewayPlugin> _plugins = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PluginManifest> _manifests = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _enabledPlugins = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _pluginEnabledAt = new(StringComparer.OrdinalIgnoreCase);
    // Serialize state writes through persistence and publication.
    private readonly Lock _stateLock = new();
    private FrozenDictionary<string, DateTimeOffset?> _publishedEnabledPlugins = FrozenDictionary<string, DateTimeOffset?>.Empty;
    private readonly ILogger<GatewayPluginManager> _logger;
    private readonly IGatewaySnapshotPublisher _snapshotPublisher;
    private readonly ExternalGatewayPluginHost _externalPluginHost;
    private readonly IGatewayPluginRepository? _pluginRepository;
    private readonly IPluginConfigurationRepository? _bindingRepository;
    private readonly Dictionary<string, GatewayPluginEntity> _persistedPlugins = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    /// <summary>
    /// Creates an instance of <see cref="GatewayPluginManager"/> with the supplied inputs.
    /// </summary>
    /// <param name="plugins">The plugins used for gateway plugin manager.</param>
    /// <param name="configuration">The configuration source to read for this operation.</param>
    /// <param name="hostEnv">The host env used for gateway plugin manager.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    /// <param name="snapshotPublisher">The snapshot publisher used for gateway plugin manager.</param>
    /// <param name="externalPluginHost">The external plugin host used for gateway plugin manager.</param>
    /// <param name="pluginRepository">The optional plugin repository for this operation.</param>
    /// <param name="bindingRepository">The optional binding repository for this operation.</param>
    public GatewayPluginManager(
        IEnumerable<IGatewayPlugin> plugins,
        IConfiguration configuration,
        IHostEnvironment hostEnv,
        ILogger<GatewayPluginManager> logger,
        IGatewaySnapshotPublisher snapshotPublisher,
        ExternalGatewayPluginHost externalPluginHost,
        IGatewayPluginRepository? pluginRepository = null,
        IPluginConfigurationRepository? bindingRepository = null)
    {
        _logger = logger;
        _snapshotPublisher = snapshotPublisher;
        _externalPluginHost = externalPluginHost;
        _pluginRepository = pluginRepository;
        _bindingRepository = bindingRepository;

        foreach (var plugin in plugins)
        {
            _plugins[plugin.PluginId] = plugin;
            _manifests[plugin.Manifest.Id] = plugin.Manifest;
            _enabledPlugins[plugin.PluginId] = true;
            _pluginEnabledAt[plugin.PluginId] = DateTimeOffset.UtcNow;

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug(
                    "Plugin '{PluginName}' v{Version} ({PluginId}) registered, enabled: {Enabled}",
                    plugin.DisplayName, plugin.Version, plugin.PluginId,
                    _enabledPlugins[plugin.PluginId]);
            }
        }

        foreach (var manifest in _externalPluginHost.Manifests)
        {
            if (_manifests.ContainsKey(manifest.Id))
            {
                _logger.LogWarning("External plugin '{PluginId}' conflicts with an existing plugin and was ignored", manifest.Id);
                continue;
            }

            _manifests[manifest.Id] = manifest;
            _enabledPlugins[manifest.Id] = true;
            _pluginEnabledAt[manifest.Id] = DateTimeOffset.UtcNow;
        }

        // Database is authoritative. The legacy JSON file is imported only when the database has no rows.
        LoadState(hostEnv.ContentRootPath);
        PublishEnabledPlugins();
        CleanupNativeBindings();

        // External manifests stay metadata-only here. Assemblies are loaded only while preparing
        // an enabled plugin runtime domain, never during manager construction or discovery.
        SaveState();
    }

    /// <inheritdoc />
    public IReadOnlyList<IGatewayPlugin> GetAllPlugins() => _plugins.Values.ToList().AsReadOnly();

    /// <inheritdoc />
    public IGatewayPlugin? GetPlugin(string pluginId) =>
        string.IsNullOrWhiteSpace(pluginId) ? null : _plugins.GetValueOrDefault(pluginId.Trim());

    /// <inheritdoc />
    public IReadOnlyList<PluginManifest> GetAllManifests() =>
        _manifests.Values.OrderBy(manifest => manifest.Order).ThenBy(manifest => manifest.Id, StringComparer.Ordinal).ToArray();

    /// <inheritdoc />
    public PluginManifest? GetManifest(string pluginId) =>
        string.IsNullOrWhiteSpace(pluginId) ? null : _manifests.GetValueOrDefault(pluginId.Trim());

    /// <inheritdoc />
    public bool IsPluginEnabled(string pluginId) => EnabledPlugins.ContainsKey(pluginId);

    /// <summary>
    /// Gets the published enabled plugins and their activation times.
    /// </summary>
    internal FrozenDictionary<string, DateTimeOffset?> EnabledPlugins => Volatile.Read(ref _publishedEnabledPlugins);

    /// <summary>
    /// Publishes stable membership after startup or an accepted state change.
    /// </summary>
    private void PublishEnabledPlugins() =>
        Volatile.Write(ref _publishedEnabledPlugins, _enabledPlugins
            .Where(pair => pair.Value)
            .ToFrozenDictionary(pair => pair.Key,
                pair => _pluginEnabledAt.TryGetValue(pair.Key, out var at) ? at : (DateTimeOffset?)null,
                StringComparer.OrdinalIgnoreCase));

    /// <inheritdoc />
    public IReadOnlyList<PluginRuntimeState> GetPluginStates()
    {
        var enabledPlugins = EnabledPlugins;
        return GetAllManifests().Select(manifest =>
        {
            var missingDependencies = manifest.Dependencies
                .Where(d => !enabledPlugins.ContainsKey(d.PluginId))
                .Select(d => d.PluginId).ToArray();
            var bindingTargets = GetBindingTargets(manifest.Id);
            var enabled = enabledPlugins.TryGetValue(manifest.Id, out var enabledAt);
            var registration = _externalPluginHost.Registrations.FirstOrDefault(x => string.Equals(x.Manifest.Id, manifest.Id, StringComparison.OrdinalIgnoreCase));
            var health = !enabled ? "Disabled"
                : registration is { Status: ExternalPluginRegistrationStatus.DependencyUnsatisfied or ExternalPluginRegistrationStatus.LoadFailed or ExternalPluginRegistrationStatus.InvalidManifest } ? "Unhealthy"
                : missingDependencies.Length > 0 ? "Degraded" : "Healthy";
            return new PluginRuntimeState(
                manifest,
                enabled,
                registration == null,
                missingDependencies,
                bindingTargets,
                health,
                registration?.Status,
                registration?.Error,
                enabledAt);
        }).ToArray();
    }

    /// <inheritdoc/>
    public PluginStateChangeResult ValidatePluginStateChange(string pluginId, bool enabled)
    {
        if (!_manifests.TryGetValue(pluginId, out var manifest))
        {
            _logger.LogWarning("Cannot enable/disable unknown plugin: {PluginId}", pluginId);
            return new(false, $"Plugin '{pluginId}' not found.");
        }

        if (enabled)
        {
            var missing = manifest.Dependencies
                .Where(d => !IsPluginEnabled(d.PluginId))
                .Select(d => d.PluginId).ToArray();
            if (missing.Length > 0)
            {
                return new(false, $"Dependencies must be enabled first: {string.Join(", ", missing)}.");
            }
        }
        else
        {
            var dependents = _manifests.Values
                .Where(m => IsPluginEnabled(m.Id) && m.Dependencies.Any(d => string.Equals(d.PluginId, pluginId, StringComparison.OrdinalIgnoreCase)))
                .Select(m => m.Id).ToArray();
            if (dependents.Length > 0)
            {
                return new(false, $"Disable dependents first: {string.Join(", ", dependents)}.");
            }

            var bindingTargets = GetBindingTargets(pluginId);
            if (bindingTargets.Length > 0)
            {
                return new(false, $"Remove plugin bindings first: {string.Join(", ", bindingTargets)}.");
            }
        }

        return PluginStateChangeResult.Success;
    }

    /// <inheritdoc/>
    public PluginStateChangeResult SetPluginEnabled(string pluginId, bool enabled)
    {
        using var stateLock = _stateLock.EnterScope();
        var validation = ValidatePluginStateChange(pluginId, enabled);
        if (!validation.Succeeded)
        {
            return validation;
        }

        var previous = _enabledPlugins[pluginId];
        var previousEnabledAt = _pluginEnabledAt.TryGetValue(pluginId, out var previousAt) ? previousAt : (DateTimeOffset?)null;
        _enabledPlugins[pluginId] = enabled;
        if (enabled && !_pluginEnabledAt.ContainsKey(pluginId))
        {
            _pluginEnabledAt[pluginId] = DateTimeOffset.UtcNow;
        }
        else if (!enabled)
        {
            _pluginEnabledAt.Remove(pluginId);
        }

        try
        {
            SaveStateOrThrow();
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Plugin '{PluginId}' {Action}", pluginId, enabled ? "enabled" : "disabled");
            }
        }
        catch (Exception ex)
        {
            _enabledPlugins[pluginId] = previous;
            if (previousEnabledAt.HasValue)
            {
                _pluginEnabledAt[pluginId] = previousEnabledAt.Value;
            }
            else
            {
                _pluginEnabledAt.Remove(pluginId);
            }

            _logger.LogError(ex, "Failed to persist plugin '{PluginId}' state", pluginId);
            return new(false, "Plugin state storage failed. The previous enabled state is unchanged.") { Status = PluginStateChangeStatus.StorageFailed };
        }

        PublishEnabledPlugins();
        return PluginStateChangeResult.Success;
    }

    /// <summary>
    /// Returns binding targets for the current operation.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    private string[] GetBindingTargets(string pluginId)
    {
        var snapshot = _snapshotPublisher.Current;
        var routes = snapshot.RoutePlugins
            .Where(pair => pair.Value.Any(binding => string.Equals(binding.PluginId, pluginId, StringComparison.OrdinalIgnoreCase)))
            .Select(pair => $"route:{pair.Key}");
        var clusters = snapshot.ClusterPlugins
            .Where(pair => pair.Value.Any(binding => string.Equals(binding.PluginId, pluginId, StringComparison.OrdinalIgnoreCase)))
            .Select(pair => $"cluster:{pair.Key}");
        return routes.Concat(clusters).OrderBy(target => target, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Removes obsolete native bindings data.
    /// </summary>
    private void CleanupNativeBindings()
    {
        if (_bindingRepository is null)
        {
            return;
        }

        try
        {
            var bindings = _bindingRepository.GetBindingsAsync(CancellationToken.None).GetAwaiter().GetResult();
            var orphans = bindings
                .Where(b => b.PluginId.StartsWith("native.route.", StringComparison.OrdinalIgnoreCase)
                         || b.PluginId.StartsWith("native.cluster.", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (orphans.Length == 0)
            {
                return;
            }

            foreach (var orphan in orphans)
            {
                try
                {
                    _bindingRepository.DeleteBindingAsync(orphan.Id, CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete native orphan binding {BindingId}", orphan.Id);
                }
            }

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Cleaned up {Count} native orphan plugin binding(s) after removing native adapters", orphans.Length);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to clean up native orphan bindings");
        }
    }

    /// <inheritdoc />
    public void SaveState()
    {
        using var stateLock = _stateLock.EnterScope();
        try
        {
            SaveStateOrThrow();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save plugin state to gateway_plugins");
        }
    }

    /// <summary>
    /// Saves state or throw for later use.
    /// </summary>
    private void SaveStateOrThrow()
    {
        if (_pluginRepository == null)
        {
            throw new InvalidOperationException("Plugin state persistence is unavailable because no gateway plugin repository is registered.");
        }

        SaveStateAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Saves state for later use.
    /// </summary>
    private async Task SaveStateAsync()
    {
        foreach (var manifest in _manifests.Values)
        {
            var now = DateTime.UtcNow;
            var registration = GetExternalRegistration(manifest.Id);
            _persistedPlugins.TryGetValue(manifest.Id, out var persisted);
            var enabled = _enabledPlugins.GetValueOrDefault(manifest.Id);
            var entity = new GatewayPluginEntity
            {
                PluginId = manifest.Id,
                Version = manifest.Version,
                Enabled = enabled,
                IsBuiltIn = registration == null,
                SourcePath = registration?.ManifestPath,
                RegistrationStatus = registration?.Status.ToString() ?? "Loaded",
                LastError = registration?.Error,
                InstalledAt = persisted?.InstalledAt ?? now,
                UpdatedAt = now,
                EnabledAt = enabled && _pluginEnabledAt.TryGetValue(manifest.Id, out var enabledAt)
                    ? enabledAt.UtcDateTime
                    : (persisted?.EnabledAt)
            };
            await _pluginRepository!.UpsertAsync(entity).ConfigureAwait(false);
            _persistedPlugins[manifest.Id] = entity;
        }

        _logger.LogDebug("Plugin state saved to gateway_plugins");
    }

    /// <summary>
    /// Loads state for the current operation.
    /// </summary>
    /// <param name="contentRoot">The content root used for gateway plugin manager.</param>
    private void LoadState(string contentRoot)
    {
        if (_pluginRepository == null)
        {
            _logger.LogWarning("Plugin state persistence is unavailable because no gateway plugin repository is registered");
            return;
        }

        try
        {
            var rows = _pluginRepository.GetAllAsync().GetAwaiter().GetResult();
            var legacyPath = Path.Combine(contentRoot, "plugin-states.json");
            if (rows.Count == 0 && File.Exists(legacyPath))
            {
                var legacy = JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(legacyPath))
                    ?? throw new InvalidDataException("Legacy plugin state must be a JSON object.");

                foreach (var (id, enabled) in legacy)
                {
                    if (!_manifests.ContainsKey(id))
                    {
                        continue;
                    }

                    _enabledPlugins[id] = enabled;
                    if (!enabled)
                    {
                        _pluginEnabledAt.Remove(id);
                    }
                }

                // Keep the source until all imported states have been persisted.
                SaveStateOrThrow();
                File.Move(legacyPath, legacyPath + ".migrated", overwrite: false);
                rows = _pluginRepository.GetAllAsync().GetAwaiter().GetResult();
            }


            foreach (var row in rows)
            {
                _persistedPlugins[row.PluginId] = row;
                if (!_manifests.ContainsKey(row.PluginId))
                {
                    continue;
                }

                _enabledPlugins[row.PluginId] = row.Enabled;
                if (row.Enabled && row.EnabledAt.HasValue)
                {
                    _pluginEnabledAt[row.PluginId] = row.EnabledAt.Value;
                }
                else if (!row.Enabled)
                {
                    _pluginEnabledAt.Remove(row.PluginId);
                }

                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("Plugin '{PluginId}' state loaded from gateway_plugins: {Enabled}", row.PluginId, row.Enabled);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load plugin state from gateway_plugins");
        }
    }

    /// <inheritdoc />
    public PluginStateChangeResult InstallPlugin(string sourceDirectory)
    {
        using var stateLock = _stateLock.EnterScope();
        if (!_externalPluginHost.TryInstall(sourceDirectory, out var error))
        {
            return new(false, error);
        }

        // Register the newly installed manifest
        var newManifests = _externalPluginHost.Manifests
            .Where(m => !_manifests.ContainsKey(m.Id))
            .ToArray();

        foreach (var manifest in newManifests)
        {
            _manifests[manifest.Id] = manifest;
            _enabledPlugins[manifest.Id] = true;
            _pluginEnabledAt[manifest.Id] = DateTimeOffset.UtcNow;
        }

        SaveState();
        PublishEnabledPlugins();
        return PluginStateChangeResult.Success;
    }

    /// <inheritdoc />
    public PluginStateChangeResult UninstallPlugin(string pluginId)
    {
        using var stateLock = _stateLock.EnterScope();
        var registration = GetExternalRegistration(pluginId);
        if (registration == null)
        {
            return new(false, $"Plugin '{pluginId}' is a built-in plugin and cannot be uninstalled.");
        }

        if (IsPluginEnabled(pluginId))
        {
            return new(false, "Plugin must be disabled before uninstalling.");
        }

        var bindingTargets = GetBindingTargets(pluginId);
        if (bindingTargets.Length > 0)
        {
            return new(false, $"Remove plugin bindings first: {string.Join(", ", bindingTargets)}.");
        }

        if (!_externalPluginHost.TryUninstall(pluginId, out var error))
        {
            return new(false, error);
        }

        _manifests.Remove(pluginId);
        _enabledPlugins.Remove(pluginId);
        _persistedPlugins.Remove(pluginId);

        // Remove from database
        if (_pluginRepository != null)
        {
            try
            {
                _pluginRepository.DeleteAsync(pluginId).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete plugin {PluginId} from database", pluginId);
            }
        }

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Plugin '{PluginId}' uninstalled", pluginId);
        }
        return PluginStateChangeResult.Success;
    }

    /// <inheritdoc />
    public PluginStateChangeResult UpgradePlugin(string pluginId, string sourceDirectory)
    {
        using var stateLock = _stateLock.EnterScope();
        var registration = GetExternalRegistration(pluginId);
        if (registration == null)
        {
            return new(false, $"Plugin '{pluginId}' is a built-in plugin and cannot be upgraded.");
        }

        if (IsPluginEnabled(pluginId))
        {
            return new(false, "Plugin must be disabled before upgrading.");
        }

        if (!_externalPluginHost.TryUpgrade(pluginId, sourceDirectory, out var error))
        {
            return new(false, error);
        }

        // Update manifest in catalog
        var updatedRegistration = GetExternalRegistration(pluginId);
        if (updatedRegistration != null)
        {
            _manifests[pluginId] = updatedRegistration.Manifest;
        }
        SaveState();
        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Plugin '{PluginId}' upgraded", pluginId);
        }
        return PluginStateChangeResult.Success;
    }

    /// <summary>
    /// Returns external registration for the current operation.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    private ExternalPluginRegistration? GetExternalRegistration(string pluginId) =>
        _externalPluginHost.Registrations.FirstOrDefault(x =>
            string.Equals(x.Manifest.Id, pluginId, StringComparison.OrdinalIgnoreCase));
}
