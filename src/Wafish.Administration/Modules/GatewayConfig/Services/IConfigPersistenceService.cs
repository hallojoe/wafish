using System.Text.Json;
using Wafish.Dashboard.Modules.GatewayConfig.Models;

namespace Wafish.Dashboard.Modules.GatewayConfig.Services;

/// <summary>
/// Interface for configuration snapshot management: export/import, version history, rollback, and validation.
/// Snapshots are persisted via <see cref="Wafish.Storage.IConfigHistoryRepository"/>.
/// </summary>
public interface IConfigPersistenceService
{
    /// <summary>
    /// Export full configuration in standard YARP format.
    /// </summary>
    Task<JsonElement> ExportFullConfigAsync();

    /// <summary>
    /// Import full configuration from standard YARP format. Returns detailed result.
    /// </summary>
    /// <param name="config">The config used for config persistence.</param>
    /// <param name="clientIp">The optional client IP for this operation.</param>
    Task<ImportResult> ImportFullConfigAsync(JsonElement config, string? clientIp = null);

    /// <summary>
    /// Save a configuration snapshot for version management.
    /// </summary>
    /// <param name="description">The description to persist.</param>
    /// <param name="clientIp">The client IP to persist.</param>
    Task<ConfigSnapshot> SaveSnapshotAsync(string? description = null, string? clientIp = null);

    /// <summary>
    /// Get configuration history (async).
    /// </summary>
    Task<IReadOnlyList<ConfigSnapshot>> GetHistoryAsync();

    /// <summary>
    /// Get configuration history (synchronous wrapper for compatibility).
    /// </summary>
    IReadOnlyList<ConfigSnapshot> GetHistory();

    /// <summary>
    /// Rollback to a specific version.
    /// </summary>
    /// <param name="versionId">The version ID used for config persistence.</param>
    /// <param name="clientIp">The optional client IP for this operation.</param>
    Task<bool> RollbackAsync(string versionId, string? clientIp = null);

    /// <summary>
    /// Clear all configuration history snapshots.
    /// </summary>
    Task ClearHistoryAsync();

    /// <summary>
    /// Validate configuration against basic YARP structure requirements.
    /// </summary>
    /// <param name="config">The config to check before use.</param>
    ValidationResult ValidateConfig(JsonElement config);
}
