using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wafish.Plugins;

namespace Wafish.Dashboard.Infrastructure.Plugin;

/// <summary>
/// External plugin discovery and load result. Discovery never loads the entry assembly.
/// </summary>
/// <param name="Manifest">The manifest included in this external plugin registration.</param>
/// <param name="ManifestPath">The manifest path included in this external plugin registration.</param>
/// <param name="Status">The status included in this external plugin registration.</param>
/// <param name="Error">The optional error for this operation.</param>
/// <param name="IsCollectible">The is collectible included in this external plugin registration.</param>
/// <param name="IsLoadContextAlive">The optional is load context alive for this operation.</param>
public sealed record ExternalPluginRegistration(
    PluginManifest Manifest,
    string ManifestPath,
    ExternalPluginRegistrationStatus Status,
    string? Error = null,
    bool IsCollectible = false,
    bool? IsLoadContextAlive = null);

/// <summary>
/// Discovers plugin.json files without loading plugin assemblies and activates enabled plugins in collectible contexts.
/// </summary>
public sealed class ExternalGatewayPluginHost : IDisposable, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ILogger<ExternalGatewayPluginHost> _logger;
    private readonly string _pluginRoot;
    private readonly ConcurrentDictionary<string, ExternalPluginRegistration> _registrations = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ExternalPluginRuntimeLoad> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, WeakReference> _unloadingContexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _shutdownGate = new();
    private Task? _shutdownTask;

    /// <summary>
    /// Creates an instance of <see cref="ExternalGatewayPluginHost"/> with the supplied inputs.
    /// </summary>
    /// <param name="environment">The environment used for external gateway plugin host.</param>
    /// <param name="configuration">The configuration source to read for this operation.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public ExternalGatewayPluginHost(
        IHostEnvironment environment,
        IConfiguration configuration,
        ILogger<ExternalGatewayPluginHost> logger)
    {
        _logger = logger;
        var configuredRoot = configuration["Gateway:Dashboard:PluginDirectory"];
        _pluginRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(configuredRoot)
            ? Path.Combine(environment.ContentRootPath, "plugins")
            : Path.IsPathRooted(configuredRoot) ? configuredRoot : Path.Combine(environment.ContentRootPath, configuredRoot));

        Discover();
    }

    public IReadOnlyList<ExternalPluginRegistration> Registrations
    {
        get
        {
            RefreshUnloadStatuses();
            return _registrations.Values.OrderBy(x => x.Manifest.Order).ThenBy(x => x.Manifest.Id, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public IReadOnlyList<PluginManifest> Manifests => Registrations.Select(x => x.Manifest).ToList();

    public IReadOnlyList<IGatewayPlugin> LoadedPlugins => _loaded.Values.Select(x => x.CurrentPlugin).OfType<IGatewayPlugin>().ToList();

    /// <summary>
    /// Handles activate enabled.
    /// </summary>
    /// <param name="isEnabled">The is enabled used for external gateway plugin host.</param>
    /// <param name="availableManifests">The available manifests used for external gateway plugin host.</param>
    public void ActivateEnabled(
        Func<string, bool> isEnabled,
        IReadOnlyDictionary<string, PluginManifest> availableManifests)
    {
        foreach (var registration in Registrations)
        {
            var pluginId = registration.Manifest.Id;
            if (registration.Status == ExternalPluginRegistrationStatus.InvalidManifest)
            {
                continue;
            }

            if (!isEnabled(pluginId))
            {
                UpdateStatus(pluginId, ExternalPluginRegistrationStatus.Disabled);
                continue;
            }

            var dependencyErrors = PluginDependencyValidator.Validate(registration.Manifest, availableManifests);
            if (dependencyErrors.Count > 0)
            {
                UpdateStatus(pluginId, ExternalPluginRegistrationStatus.DependencyUnsatisfied, string.Join("; ", dependencyErrors));
                continue;
            }

            Load(registration);
        }
    }

    /// <summary>
    /// Attempts to activate and reports whether it succeeds.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="availableManifests">The available manifests used for external gateway plugin host.</param>
    /// <param name="error">Receives the reason the operation failed.</param>
    public bool TryActivate(
        string pluginId,
        IReadOnlyDictionary<string, PluginManifest> availableManifests,
        out string? error)
    {
        error = null;
        lock (_shutdownGate)
        {
            if (_shutdownTask != null)
            {
                error = "External plugin host is stopping.";
                return false;
            }
        }

        if (!_registrations.TryGetValue(pluginId, out var registration))
        {
            error = $"External plugin '{pluginId}' was not discovered.";
            return false;
        }

        if (_loaded.ContainsKey(pluginId))
        {
            return true;
        }

        var dependencyErrors = PluginDependencyValidator.Validate(registration.Manifest, availableManifests);
        if (dependencyErrors.Count > 0)
        {
            error = string.Join("; ", dependencyErrors);
            UpdateStatus(pluginId, ExternalPluginRegistrationStatus.DependencyUnsatisfied, error);
            return false;
        }

        return Load(registration, out error);
    }

    /// <summary>
    /// Takes external gateway plugin host out of active use.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    public void Deactivate(string pluginId) => DeactivateAsync(pluginId).AsTask().GetAwaiter().GetResult();

    /// <summary>
    /// Takes external gateway plugin host out of active use.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    public async ValueTask DeactivateAsync(string pluginId)
    {
        ExternalPluginRuntimeLoad? loaded;
        lock (_shutdownGate)
            _loaded.TryGetValue(pluginId, out loaded);

        if (loaded != null)
        {
            try
            {
                await loaded.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                lock (_shutdownGate)
                    _loaded.TryRemove(new KeyValuePair<string, ExternalPluginRuntimeLoad>(pluginId, loaded));
            }
        }
        else if (_registrations.ContainsKey(pluginId))
        {
            UpdateStatus(pluginId, ExternalPluginRegistrationStatus.Disabled);
        }
    }

    /// <summary>
    /// Handles discover external gateway plugin host.
    /// </summary>
    private void Discover()
    {
        if (!Directory.Exists(_pluginRoot))
        {
            return;
        }

        foreach (var manifestPath in Directory.EnumerateFiles(_pluginRoot, "plugin.json", SearchOption.AllDirectories))
        {
            try
            {
                using var stream = File.OpenRead(manifestPath);
                var manifest = JsonSerializer.Deserialize<PluginManifest>(stream, JsonOptions)
                    ?? throw new InvalidDataException("Manifest is empty.");
                ValidateManifest(manifest, manifestPath);
                if (_registrations.ContainsKey(manifest.Id))
                {
                    throw new InvalidDataException($"Duplicate plugin id '{manifest.Id}'.");
                }

                _registrations[manifest.Id] = new ExternalPluginRegistration(
                    manifest, manifestPath, ExternalPluginRegistrationStatus.Discovered);
            }
            catch (Exception ex)
            {
                var fallbackId = $"invalid:{Path.GetRelativePath(_pluginRoot, manifestPath)}";
                var invalid = new PluginManifest(
                    fallbackId,
                    Path.GetFileName(Path.GetDirectoryName(manifestPath)) ?? fallbackId,
                    "0.0.0",
                    [],
                    [],
                    0,
                    new PluginResourceRequirements(),
                    [],
                    "Invalid external plugin manifest.");
                _registrations[fallbackId] = new ExternalPluginRegistration(
                    invalid, manifestPath, ExternalPluginRegistrationStatus.InvalidManifest, ex.Message);
                _logger.LogWarning(ex, "External plugin manifest {ManifestPath} is invalid", manifestPath);
            }
        }
    }

    /// <summary>
    /// Checks for the presence of manifest.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    public bool HasManifest(string pluginId) =>
        _registrations.ContainsKey(pluginId);

    /// <summary>
    /// Loads runtime for the current operation.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    public ExternalPluginRuntimeLoad LoadRuntime(string pluginId)
    {
        lock (_shutdownGate)
            ObjectDisposedException.ThrowIf(_shutdownTask != null, this);

        if (!_registrations.TryGetValue(pluginId, out var registration))
        {
            throw new KeyNotFoundException($"External plugin manifest '{pluginId}' was not discovered.");
        }

        CollectiblePluginLoadContext? context = null;

        try
        {
            var manifest = registration.Manifest;
            var pluginDirectory = Path.GetDirectoryName(registration.ManifestPath)!;
            var assemblyPath = Path.GetFullPath(Path.Combine(pluginDirectory, manifest.EntryAssembly!));
            if (!assemblyPath.StartsWith(Path.GetFullPath(pluginDirectory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("entryAssembly must stay inside the plugin directory.");
            }

            if (!File.Exists(assemblyPath))
            {
                throw new FileNotFoundException("Plugin entry assembly was not found.", assemblyPath);
            }

            context = new CollectiblePluginLoadContext(assemblyPath);
            var assembly = context.LoadFromAssemblyPath(assemblyPath);
            var entryType = assembly.GetType(manifest.EntryType!, throwOnError: true, ignoreCase: false)!;
            if (!typeof(IGatewayPlugin).IsAssignableFrom(entryType))
            {
                throw new InvalidCastException($"Entry type '{manifest.EntryType}' does not implement {nameof(IGatewayPlugin)}.");
            }

            var plugin = (IGatewayPlugin)(Activator.CreateInstance(entryType)
                ?? throw new InvalidOperationException($"Could not create plugin entry type '{manifest.EntryType}'."));
            if (!string.Equals(plugin.PluginId, manifest.Id, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Entry plugin id '{plugin.PluginId}' does not match manifest id '{manifest.Id}'.");
            }

            UpdateStatus(manifest.Id, ExternalPluginRegistrationStatus.Loaded, isCollectible: true, isLoadContextAlive: true);
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("External plugin {PluginId} v{Version} loaded into a candidate runtime domain from {AssemblyPath}", manifest.Id, manifest.Version, assemblyPath);
            }
            return new ExternalPluginRuntimeLoad(plugin, context, reference => TrackRuntimeUnload(manifest.Id, reference));
        }
        catch (Exception ex)
        {
            context?.Unload();
            UpdateStatus(registration.Manifest.Id, ExternalPluginRegistrationStatus.LoadFailed, ex.Message);
            _logger.LogError(ex, "External plugin {PluginId} failed to load", registration.Manifest.Id);
            throw;
        }
    }

    /// <summary>
    /// Tracks runtime unload until the operation completes.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="contextReference">The context reference used for external gateway plugin host.</param>
    private void TrackRuntimeUnload(string pluginId, WeakReference contextReference)
    {
        _unloadingContexts[pluginId] = contextReference;
        UpdateStatus(pluginId, ExternalPluginRegistrationStatus.UnloadPending, isCollectible: true, isLoadContextAlive: true);
    }

    /// <summary>
    /// Loads external gateway plugin host for the current operation.
    /// </summary>
    /// <param name="registration">The registration used for external gateway plugin host.</param>
    private bool Load(ExternalPluginRegistration registration) => Load(registration, out _);

    /// <summary>
    /// Loads external gateway plugin host for the current operation.
    /// </summary>
    /// <param name="registration">The registration used for external gateway plugin host.</param>
    /// <param name="error">Receives the reason the operation failed.</param>
    private bool Load(ExternalPluginRegistration registration, out string? error)
    {
        lock (_shutdownGate)
        {
            try
            {
                ObjectDisposedException.ThrowIf(_shutdownTask != null, this);
                if (!_loaded.ContainsKey(registration.Manifest.Id))
                {
                    var runtime = LoadRuntime(registration.Manifest.Id);
                    _unloadingContexts.TryRemove(registration.Manifest.Id, out _);
                    _loaded[registration.Manifest.Id] = runtime;
                }
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>
    /// Validates manifest before it is used.
    /// </summary>
    /// <param name="manifest">The manifest to check before use.</param>
    /// <param name="manifestPath">The manifest path to check before use.</param>
    private static void ValidateManifest(PluginManifest manifest, string manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifest.Id))
        {
            throw new InvalidDataException("id is required.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Name))
        {
            throw new InvalidDataException("name is required.");
        }

        if (!SemanticVersion.TryParse(manifest.Version, out _))
        {
            throw new InvalidDataException($"version '{manifest.Version}' is not semantic versioning compatible.");
        }

        if (string.IsNullOrWhiteSpace(manifest.EntryAssembly))
        {
            throw new InvalidDataException("entryAssembly is required for external plugins.");
        }

        if (string.IsNullOrWhiteSpace(manifest.EntryType))
        {
            throw new InvalidDataException("entryType is required for external plugins.");
        }

        if (Path.IsPathRooted(manifest.EntryAssembly))
        {
            throw new InvalidDataException("entryAssembly must be relative to plugin.json.");
        }

        _ = manifestPath;
    }

    /// <summary>
    /// Updates status with the supplied values.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="status">The status used for external gateway plugin host.</param>
    /// <param name="error">The optional error for this operation.</param>
    /// <param name="isCollectible">The is collectible used for external gateway plugin host.</param>
    /// <param name="isLoadContextAlive">The optional is load context alive for this operation.</param>
    private void UpdateStatus(
        string pluginId,
        ExternalPluginRegistrationStatus status,
        string? error = null,
        bool isCollectible = false,
        bool? isLoadContextAlive = null)
    {
        if (!_registrations.TryGetValue(pluginId, out var current))
        {
            return;
        }

        _registrations[pluginId] = current with
        {
            Status = status,
            Error = error,
            IsCollectible = isCollectible,
            IsLoadContextAlive = isLoadContextAlive
        };
    }

    /// <summary>
    /// Refreshes unload statuses from its source.
    /// </summary>
    private void RefreshUnloadStatuses()
    {
        foreach (var (pluginId, contextReference) in _unloadingContexts.ToArray())
        {
            if (contextReference.IsAlive)
            {
                UpdateStatus(pluginId, ExternalPluginRegistrationStatus.UnloadPending, isCollectible: true, isLoadContextAlive: true);
                continue;
            }

            UpdateStatus(pluginId, ExternalPluginRegistrationStatus.Unloaded, isCollectible: true, isLoadContextAlive: false);
            _unloadingContexts.TryRemove(pluginId, out _);
        }
    }

    /// <summary>
    /// Install a plugin from a source directory by copying it into the plugin root and re-discovering.
    /// </summary>
    /// <param name="sourceDirectory">The source directory used for external gateway plugin host.</param>
    /// <param name="error">Receives the reason the operation failed.</param>
    public bool TryInstall(string sourceDirectory, out string? error)
    {
        error = null;

        try
        {
            if (!Directory.Exists(sourceDirectory))
            {
                error = $"Source directory '{sourceDirectory}' does not exist.";
                return false;
            }

            var manifestPath = Path.Combine(sourceDirectory, "plugin.json");
            if (!File.Exists(manifestPath))
            {
                error = "Source directory does not contain a plugin.json manifest.";
                return false;
            }

            PluginManifest manifest;
            using (var stream = File.OpenRead(manifestPath))
            {
                manifest = JsonSerializer.Deserialize<PluginManifest>(stream, JsonOptions)
                    ?? throw new InvalidDataException("Manifest is empty.");
                ValidateManifest(manifest, manifestPath);
            }

            if (_registrations.ContainsKey(manifest.Id))
            {
                error = $"Plugin '{manifest.Id}' is already registered. Use upgrade instead.";
                return false;
            }

            var targetDir = Path.Combine(_pluginRoot, manifest.Id);
            if (Directory.Exists(targetDir))
            {
                Directory.Delete(targetDir, recursive: true);
            }

            CopyDirectory(sourceDirectory, targetDir);

            var newManifestPath = Path.Combine(targetDir, "plugin.json");
            _registrations[manifest.Id] = new ExternalPluginRegistration(
                manifest, newManifestPath, ExternalPluginRegistrationStatus.Discovered);

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("External plugin {PluginId} v{Version} installed from {Source}", manifest.Id, manifest.Version, sourceDirectory);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            _logger.LogError(ex, "Failed to install plugin from {Source}", sourceDirectory);
            return false;
        }
    }

    /// <summary>
    /// Uninstall an external plugin: deactivate, delete directory, remove registration.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="error">Receives the reason the operation failed.</param>
    public bool TryUninstall(string pluginId, out string? error)
    {
        error = null;
        if (!_registrations.TryGetValue(pluginId, out var registration))
        {
            error = $"External plugin '{pluginId}' was not found.";
            return false;
        }

        if (registration.Status == ExternalPluginRegistrationStatus.InvalidManifest)
        {
            error = "Cannot uninstall a plugin with an invalid manifest.";
            return false;
        }

        if (_loaded.ContainsKey(pluginId))
        {
            error = "Plugin must be disabled before uninstalling.";
            return false;
        }

        try
        {
            var pluginDir = Path.GetDirectoryName(registration.ManifestPath);
            if (!string.IsNullOrEmpty(pluginDir) && Directory.Exists(pluginDir))
            {
                Directory.Delete(pluginDir, recursive: true);
            }

            _registrations.TryRemove(pluginId, out _);
            _unloadingContexts.TryRemove(pluginId, out _);
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("External plugin {PluginId} uninstalled", pluginId);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            _logger.LogError(ex, "Failed to uninstall plugin {PluginId}", pluginId);
            return false;
        }
    }

    /// <summary>
    /// Upgrade an external plugin: deactivate, replace files, re-discover.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="sourceDirectory">The source directory used for external gateway plugin host.</param>
    /// <param name="error">Receives the reason the operation failed.</param>
    public bool TryUpgrade(string pluginId, string sourceDirectory, out string? error)
    {
        error = null;
        if (!_registrations.TryGetValue(pluginId, out var registration))
        {
            error = $"External plugin '{pluginId}' was not found.";
            return false;
        }

        if (_loaded.ContainsKey(pluginId))
        {
            error = "Plugin must be disabled before upgrading.";
            return false;
        }

        try
        {
            var sourceManifestPath = Path.Combine(sourceDirectory, "plugin.json");
            if (!File.Exists(sourceManifestPath))
            {
                error = "Source directory does not contain a plugin.json manifest.";
                return false;
            }

            PluginManifest newManifest;
            using (var stream = File.OpenRead(sourceManifestPath))
            {
                newManifest = JsonSerializer.Deserialize<PluginManifest>(stream, JsonOptions)
                    ?? throw new InvalidDataException("Manifest is empty.");
                ValidateManifest(newManifest, sourceManifestPath);
            }

            if (!string.Equals(newManifest.Id, pluginId, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Manifest id '{newManifest.Id}' does not match expected '{pluginId}'.";
                return false;
            }

            var pluginDir = Path.GetDirectoryName(registration.ManifestPath)!;
            Directory.Delete(pluginDir, recursive: true);
            CopyDirectory(sourceDirectory, pluginDir);

            var upgradedManifestPath = Path.Combine(pluginDir, "plugin.json");
            _registrations[pluginId] = new ExternalPluginRegistration(
                newManifest, upgradedManifestPath, ExternalPluginRegistrationStatus.Discovered);

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("External plugin {PluginId} upgraded to v{Version}", pluginId, newManifest.Version);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            _logger.LogError(ex, "Failed to upgrade plugin {PluginId}", pluginId);
            return false;
        }
    }

    /// <summary>
    /// Copies directory to the supplied destination.
    /// </summary>
    /// <param name="source">The source used for external gateway plugin host.</param>
    /// <param name="target">The target used for external gateway plugin host.</param>
    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);

        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var dest = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }

    /// <inheritdoc/>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        lock (_shutdownGate)
            return new ValueTask(_shutdownTask ??= DisposeOwnedAsync());
    }

    /// <summary>
    /// Releases resources held by owned.
    /// </summary>
    private async Task DisposeOwnedAsync()
    {
        await Task.Yield();
        var failures = new List<Exception>();
        string[] pluginIds;
        lock (_shutdownGate)
            pluginIds = _loaded.Keys.ToArray();

        foreach (var pluginId in pluginIds)
        {
            try
            {
                await DeactivateAsync(pluginId).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }

        _loaded.Clear();
        if (failures.Count > 0)
        {
            throw new AggregateException("External plugin host shutdown failed.", failures);
        }
    }

    /// <summary>
    /// Loads plugin dependencies into a context that the runtime can unload.
    /// </summary>
    private sealed class CollectiblePluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _contractAssemblyName = typeof(IGatewayPlugin).Assembly.GetName().Name!;

        /// <summary>
        /// Creates an instance of <see cref="CollectiblePluginLoadContext"/> with the supplied inputs.
        /// </summary>
        /// <param name="entryAssemblyPath">The entry assembly path used for collectible plugin load context.</param>
        public CollectiblePluginLoadContext(string entryAssemblyPath)
            : base($"GatewayPlugin:{Path.GetFileNameWithoutExtension(entryAssemblyPath)}", isCollectible: true)
        {
            _resolver = new AssemblyDependencyResolver(entryAssemblyPath);
        }

        /// <summary>
        /// Loads collectible plugin load context for the current operation.
        /// </summary>
        /// <param name="assemblyName">The assembly name used for collectible plugin load context.</param>
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (string.Equals(assemblyName.Name, _contractAssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path == null ? null : LoadFromAssemblyPath(path);
        }

        /// <summary>
        /// Loads unmanaged dll for the current operation.
        /// </summary>
        /// <param name="unmanagedDllName">The unmanaged dll name used for collectible plugin load context.</param>
        protected override nint LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path == null ? nint.Zero : LoadUnmanagedDllFromPath(path);
        }
    }
}

/// <summary>
/// Owns a loaded external plugin and releases its resources when the generation retires.
/// </summary>
public sealed class ExternalPluginRuntimeLoad : IAsyncDisposable
{
    private AssemblyLoadContext? _context;
    private IGatewayPlugin? _plugin;
    private readonly Action<WeakReference> _onUnload;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;

    /// <summary>
    /// Creates an instance of <see cref="ExternalPluginRuntimeLoad"/> with the supplied inputs.
    /// </summary>
    /// <param name="plugin">The plugin used for external plugin runtime load.</param>
    /// <param name="context">The context used for external plugin runtime load.</param>
    /// <param name="onUnload">The on unload used for external plugin runtime load.</param>
    internal ExternalPluginRuntimeLoad(IGatewayPlugin plugin, AssemblyLoadContext context, Action<WeakReference> onUnload)
    {
        _plugin = plugin;
        _context = context;
        _onUnload = onUnload;
    }

    internal IGatewayPlugin? CurrentPlugin => Volatile.Read(ref _plugin);
    public IGatewayPlugin Plugin => CurrentPlugin ?? throw new ObjectDisposedException(nameof(ExternalPluginRuntimeLoad));

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
            return new ValueTask(_disposeTask ??= DisposeOwnedAsync());
    }

    /// <summary>
    /// Releases resources held by owned.
    /// </summary>
    private async Task DisposeOwnedAsync()
    {
        var plugin = Interlocked.Exchange(ref _plugin, null);
        var context = Interlocked.Exchange(ref _context, null);
        var failures = new List<Exception>();

        try
        {
            if (plugin is IPluginRuntimeResource resource)
            {
                try
                {
                    await resource.StopResourceAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    failures.Add(DetachedFailure(ex));
                }
                finally
                {
                    resource = null!;
                }
            }
            try
            {
                if (plugin is IAsyncDisposable asynchronous)
                {
                    try
                    {
                        await asynchronous.DisposeAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        asynchronous = null!;
                    }
                }
                else if (plugin is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }
            catch (Exception ex)
            {
                failures.Add(DetachedFailure(ex));
            }
        }
        finally
        {
            plugin = null;
            if (context != null)
            {
                var reference = new WeakReference(context, trackResurrection: false);
                context.Unload();
                context = null;
                _onUnload(reference);
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("External plugin shutdown failed.", failures);
        }
    }

    // Retained failure tasks must not keep collectible exception types or stack frames alive.
    /// <summary>
    /// Handles detached failure.
    /// </summary>
    /// <param name="failure">The exception associated with the failure.</param>
    private static Exception DetachedFailure(Exception failure) => new InvalidOperationException($"{failure.GetType().FullName}: {failure.Message}");
}

/// <summary>
/// Semantic-version dependency validation used before an external assembly is loaded.
/// </summary>
public static class PluginDependencyValidator
{
    /// <summary>
    /// Checks the supplied manifest before it is used by plugin dependency validator.
    /// </summary>
    /// <param name="manifest">The manifest to check before use.</param>
    /// <param name="available">The available to check before use.</param>
    public static IReadOnlyList<string> Validate(PluginManifest manifest, IReadOnlyDictionary<string, PluginManifest> available)
    {
        var errors = new List<string>();

        foreach (var dependency in manifest.Dependencies ?? [])
        {
            if (!available.TryGetValue(dependency.PluginId, out var dependencyManifest))
            {
                errors.Add($"Missing dependency '{dependency.PluginId}'.");
                continue;
            }

            if (!SemanticVersion.TryParse(dependencyManifest.Version, out var actual))
            {
                errors.Add($"Dependency '{dependency.PluginId}' has invalid version '{dependencyManifest.Version}'.");
                continue;
            }

            if (!SemanticVersionConstraint.IsSatisfied(actual, dependency.MinimumVersion, out var constraintError))
            {
                errors.Add($"Dependency '{dependency.PluginId}' version {dependencyManifest.Version} does not satisfy '{dependency.MinimumVersion}': {constraintError}");
            }
        }

        return errors;
    }
}

/// <summary>
/// Represents a plugin version and compares its numeric and prerelease parts.
/// </summary>
/// <param name="Major">The major included in this semantic version.</param>
/// <param name="Minor">The minor included in this semantic version.</param>
/// <param name="Patch">The patch included in this semantic version.</param>
/// <param name="PreRelease">The pre release included in this semantic version.</param>
internal readonly record struct SemanticVersion(int Major, int Minor, int Patch, string? PreRelease) : IComparable<SemanticVersion>
{
    /// <summary>
    /// Attempts to read semantic version from the supplied input.
    /// </summary>
    /// <param name="value">The value to parse.</param>
    /// <param name="version">Receives the version when the operation succeeds.</param>
    public static bool TryParse(string? value, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var coreAndMetadata = value.Trim().TrimStart('v', 'V').Split('+', 2)[0];
        var parts = coreAndMetadata.Split('-', 2);
        var numbers = parts[0].Split('.');
        if (numbers.Length is < 1 or > 3 || !TryParseCoreNumber(numbers[0], out var major))
        {
            return false;
        }

        var minor = 0;
        var patch = 0;
        if (numbers.Length > 1 && !TryParseCoreNumber(numbers[1], out minor))
        {
            return false;
        }

        if (numbers.Length > 2 && !TryParseCoreNumber(numbers[2], out patch))
        {
            return false;
        }

        var preRelease = parts.Length == 2 ? parts[1] : null;
        if (preRelease != null && !IsValidPreRelease(preRelease))
        {
            return false;
        }

        version = new SemanticVersion(major, minor, patch, preRelease);
        return true;
    }

    /// <summary>
    /// Attempts to parse core number and reports whether it succeeds.
    /// </summary>
    /// <param name="value">The value to parse.</param>
    /// <param name="number">Receives the number when the operation succeeds.</param>
    private static bool TryParseCoreNumber(string value, out int number) =>
        int.TryParse(value, out number) && number >= 0 && (value.Length == 1 || value[0] != '0');

    /// <summary>
    /// Tests for the valid pre release condition.
    /// </summary>
    /// <param name="value">The value used for semantic version.</param>
    private static bool IsValidPreRelease(string value) =>
        value.Length > 0 && value.Split('.').All(identifier =>
            identifier.Length > 0
            && identifier.All(character => char.IsAsciiLetterOrDigit(character) || character == '-')
            && (!identifier.All(char.IsDigit) || identifier.Length == 1 || identifier[0] != '0'));

    /// <inheritdoc/>
    public int CompareTo(SemanticVersion other)
    {
        var result = Major.CompareTo(other.Major);
        if (result != 0)
        {
            return result;
        }

        result = Minor.CompareTo(other.Minor);
        if (result != 0)
        {
            return result;
        }

        result = Patch.CompareTo(other.Patch);
        if (result != 0)
        {
            return result;
        }

        if (PreRelease == null && other.PreRelease != null)
        {
            return 1;
        }

        if (PreRelease != null && other.PreRelease == null)
        {
            return -1;
        }

        if (PreRelease == null)
        {
            return 0;
        }

        var identifiers = PreRelease.Split('.');
        var otherIdentifiers = other.PreRelease!.Split('.');

        for (var index = 0; index < Math.Min(identifiers.Length, otherIdentifiers.Length); index++)
        {
            var identifier = identifiers[index];
            var otherIdentifier = otherIdentifiers[index];
            var numeric = int.TryParse(identifier, out var numericValue);
            var otherNumeric = int.TryParse(otherIdentifier, out var otherNumericValue);
            if (numeric && otherNumeric)
            {
                result = numericValue.CompareTo(otherNumericValue);
            }
            else if (numeric != otherNumeric)
            {
                result = numeric ? -1 : 1;
            }
            else
            {
                result = string.Compare(identifier, otherIdentifier, StringComparison.Ordinal);
            }

            if (result != 0)
            {
                return result;
            }
        }

        return identifiers.Length.CompareTo(otherIdentifiers.Length);
    }
}

/// <summary>
/// Checks whether a plugin version satisfies a configured dependency range.
/// </summary>
internal static class SemanticVersionConstraint
{
    /// <summary>
    /// Tests for the satisfied condition.
    /// </summary>
    /// <param name="actual">The actual used for semantic version constraint.</param>
    /// <param name="constraint">The constraint used for semantic version constraint.</param>
    /// <param name="error">Receives the reason the operation failed.</param>
    public static bool IsSatisfied(SemanticVersion actual, string? constraint, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(constraint))
        {
            return true;
        }

        var comparators = constraint.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var comparator in comparators)
        {
            var op = comparator.StartsWith(">=", StringComparison.Ordinal) ? ">="
                : comparator.StartsWith("<=", StringComparison.Ordinal) ? "<="
                : comparator.StartsWith('>') ? ">"
                : comparator.StartsWith('<') ? "<"
                : comparator.StartsWith('=') ? "=" : ">=";
            var versionText = op == ">=" && !comparator.StartsWith(">=", StringComparison.Ordinal)
                ? comparator
                : comparator[op.Length..];
            if (!SemanticVersion.TryParse(versionText, out var required))
            {
                error = $"invalid semantic version comparator '{comparator}'";
                return false;
            }

            var comparison = actual.CompareTo(required);
            var satisfied = op switch
            {
                ">=" => comparison >= 0,
                "<=" => comparison <= 0,
                ">" => comparison > 0,
                "<" => comparison < 0,
                "=" => comparison == 0,
                _ => false
            };
            if (!satisfied)
            {
                return false;
            }
        }

        return true;
    }
}
