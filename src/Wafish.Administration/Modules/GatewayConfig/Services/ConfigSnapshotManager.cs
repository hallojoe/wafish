using System.Text.Json;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Infrastructure.Storage;
using Wafish.Dashboard.Modules.GatewayConfig.Models;
using Wafish.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Wafish.Dashboard.Modules.GatewayConfig.Services;

/// <summary>
/// In-memory snapshot list with persistence via <see cref="IConfigHistoryRepository"/>.
/// Extracted from <see cref="ConfigPersistenceService"/> for single responsibility.
/// </summary>
internal sealed class ConfigSnapshotManager
{
    private readonly IConfigHistoryRepository _historyRepo;
    private readonly IOptionsMonitor<ConfigHistoryOptions> _options;
    private readonly ILogger _logger;
    private readonly Func<Task<JsonElement>> _exportConfig;
    private readonly List<ConfigSnapshot> _history = new();
    private readonly object _historyLock = new();
    private bool _historyLoaded;

    /// <summary>
    /// Creates an instance of <see cref="ConfigSnapshotManager"/> with the supplied inputs.
    /// </summary>
    /// <param name="historyRepo">The history repo used for config snapshot manager.</param>
    /// <param name="options">The options that supply settings for config snapshot manager.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    /// <param name="exportConfig">The export config used for config snapshot manager.</param>
    public ConfigSnapshotManager(
        IConfigHistoryRepository historyRepo,
        IOptionsMonitor<ConfigHistoryOptions> options,
        ILogger logger,
        Func<Task<JsonElement>> exportConfig)
    {
        _historyRepo = historyRepo;
        _options = options;
        _logger = logger;
        _exportConfig = exportConfig;
    }

    /// <summary>
    /// Returns max snapshots for the current operation.
    /// </summary>
    private int GetMaxSnapshots() => Math.Max(1, _options.CurrentValue.MaxSnapshots);

    /// <summary>
    /// Makes sure history loaded is available before continuing.
    /// </summary>
    private async Task EnsureHistoryLoadedAsync()
    {
        if (_historyLoaded)
        {
            return;
        }

        _historyLoaded = true;

        try
        {
            var entities = await _historyRepo.GetConfigHistoryListAsync(GetMaxSnapshots());
            lock (_historyLock)
            {
                foreach (var entity in entities)
                {
                    _history.Add(entity.ToConfigSnapshot());
                }

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("Loaded {Count} snapshots from repository", entities.Count);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load persisted snapshots");
        }
    }

    /// <summary>
    /// Saves snapshot for later use.
    /// </summary>
    /// <param name="description">The description to persist.</param>
    /// <param name="clientIp">The client IP to persist.</param>
    public async Task<ConfigSnapshot> SaveSnapshotAsync(string? description = null, string? clientIp = null)
    {
        await EnsureHistoryLoadedAsync();

        var config = await _exportConfig();

        var snapshot = new ConfigSnapshot
        {
            Description = description ?? "Manual snapshot",
            ClientIp = clientIp,
            Config = config
        };

        var maxSnapshots = GetMaxSnapshots();
        lock (_historyLock)
        {
            _history.Add(snapshot);

            while (_history.Count > maxSnapshots)
            {
                _history.RemoveAt(0);
            }
        }

        var entity = snapshot.ToEntity("dashboard-user");
        await _historyRepo.SaveConfigHistoryAsync(entity);
        await _historyRepo.DeleteOldConfigHistoryAsync(maxSnapshots);

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Snapshot saved: {VersionId}, Description: {Description}",
                snapshot.VersionId, snapshot.Description);
        }
        return snapshot;
    }

    /// <summary>
    /// Returns history for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<ConfigSnapshot>> GetHistoryAsync()
    {
        await EnsureHistoryLoadedAsync();
        lock (_historyLock)
        {
            return _history.ToList().AsReadOnly();
        }
    }

    /// <summary>
    /// Returns history for the current operation.
    /// </summary>
    public IReadOnlyList<ConfigSnapshot> GetHistory()
    {
        if (_historyLoaded && _history.Count > 0)
        {
            lock (_historyLock)
            {
                return _history.ToList().AsReadOnly();
            }
        }

        return Array.Empty<ConfigSnapshot>();
    }

    /// <summary>
    /// Clears the current history state.
    /// </summary>
    public async Task ClearHistoryAsync()
    {
        await EnsureHistoryLoadedAsync();
        lock (_historyLock)
        {
            _history.Clear();
        }

        await _historyRepo.ClearConfigHistoryAsync();
        _logger.LogInformation("Configuration history cleared");
    }

    /// <summary>
    /// Looks up snapshot in the available data.
    /// </summary>
    /// <param name="versionId">The version ID used to find a matching value.</param>
    public async Task<ConfigSnapshot?> FindSnapshotAsync(string versionId)
    {
        await EnsureHistoryLoadedAsync();
        lock (_historyLock)
        {
            return _history.FirstOrDefault(s => s.VersionId == versionId);
        }
    }
}
