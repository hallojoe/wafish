using Wafish.Storage.Entities;

namespace Wafish.Storage;

/// <summary>
/// Optional atomic quota support. Charges UTF-8 fields plus fixed row allowances, excluding database indexes and WAL.
/// </summary>
public interface IQuotaProxyLogRepository
{
    /// <summary>
    /// Writes batch with quota to the supplied destination.
    /// </summary>
    /// <param name="metadata">The metadata used for quota proxy log.</param>
    /// <param name="bodies">The bodies used for quota proxy log.</param>
    /// <param name="quota">The quota used for quota proxy log.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    Task<ProxyLogQuotaResult> WriteBatchWithQuotaAsync(IReadOnlyList<ProxyLogMetaEntity> metadata,
        IReadOnlyList<ProxyLogBodyEntity?> bodies, ProxyLogQuota quota, CancellationToken cancellationToken = default);
}

/// <summary>
/// Retained logical byte limits. Zero disables the corresponding limit. Negative limits are invalid.
/// </summary>
/// <param name="MetadataBytes">The metadata bytes included in this proxy log quota.</param>
/// <param name="BodyBytes">The body bytes included in this proxy log quota.</param>
public sealed record ProxyLogQuota(long MetadataBytes, long BodyBytes);

/// <summary>
/// Committed quota cleanup result. Discards include bodies removed with their metadata.
/// </summary>
/// <param name="MetadataBytes">The metadata bytes included in this proxy log quota result.</param>
/// <param name="BodyBytes">The body bytes included in this proxy log quota result.</param>
/// <param name="DiscardedMetadata">The discarded metadata included in this proxy log quota result.</param>
/// <param name="DiscardedBodies">The discarded bodies included in this proxy log quota result.</param>
public sealed record ProxyLogQuotaResult(long MetadataBytes, long BodyBytes, long DiscardedMetadata, long DiscardedBodies);
