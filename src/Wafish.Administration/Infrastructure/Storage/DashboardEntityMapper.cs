using System.Text.Json;
using Wafish.Dashboard.Modules.GatewayConfig.Models;
using Wafish.Storage;

namespace Wafish.Dashboard.Infrastructure.Storage;

/// <summary>
/// Dashboard-specific entity mapping extensions for ConfigSnapshot types.
/// These types live in the Dashboard assembly and cannot be mapped from the core library.
/// Route/Cluster/Destination/Audit mappings are in <see cref="ConfigEntityMapper"/>.
/// </summary>
internal static class DashboardEntityMapper
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    #region ConfigSnapshot

    /// <summary>
    /// Converts the supplied data to entity.
    /// </summary>
    /// <param name="snapshot">The snapshot extended by this method.</param>
    /// <param name="createdBy">The optional created by for this operation.</param>
    public static ConfigHistoryEntity ToEntity(this ConfigSnapshot snapshot, string? createdBy = null) => new()
    {
        VersionId = snapshot.VersionId,
        Description = snapshot.Description,
        ClientIp = snapshot.ClientIp,
        ConfigData = snapshot.Config.ToString(),
        CreatedBy = createdBy ?? "system",
        CreatedAt = snapshot.Timestamp
    };

    /// <summary>
    /// Converts the supplied data to config snapshot.
    /// </summary>
    /// <param name="entity">The entity extended by this method.</param>
    public static ConfigSnapshot ToConfigSnapshot(this ConfigHistoryEntity entity) => new()
    {
        VersionId = entity.VersionId,
        Description = entity.Description,
        ClientIp = entity.ClientIp,
        Config = JsonSerializer.Deserialize<JsonElement>(entity.ConfigData),
        Timestamp = entity.CreatedAt
    };

    /// <summary>
    /// Converts the supplied data to config snapshots.
    /// </summary>
    /// <param name="entities">The entities extended by this method.</param>
    public static List<ConfigSnapshot> ToConfigSnapshots(this IEnumerable<ConfigHistoryEntity> entities)
        => entities.Select(e => e.ToConfigSnapshot()).ToList();

    #endregion
}
