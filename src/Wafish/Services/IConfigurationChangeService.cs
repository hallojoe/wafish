using Wafish.Models;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Services;

/// <summary>
/// Complete desired route and cluster set. ExpectedVersion protects changes made after a preview.
/// </summary>
/// <param name="ExpectedVersion">The revision the caller expects before applying the update.</param>
/// <param name="Routes">The routes included in this configuration change request.</param>
/// <param name="Clusters">The clusters included in this configuration change request.</param>
public sealed record ConfigurationChangeRequest(long ExpectedVersion, IReadOnlyList<RouteConfig> Routes, IReadOnlyList<ClusterConfig> Clusters)
{
    public IReadOnlyDictionary<string, bool>? RouteActivation { get; init; }
}

/// <summary>
/// A normalized identity-level difference. Configuration bodies remain in the preview candidate.
/// </summary>
/// <param name="Kind">The kind included in this configuration change.</param>
/// <param name="Id">The ID included in this configuration change.</param>
/// <param name="Operation">The operation included in this configuration change.</param>
public sealed record ConfigurationChange(string Kind, string Id, string Operation);

/// <summary>
/// Validation and normalized changes without storage or activation.
/// </summary>
/// <param name="Valid">The valid included in this configuration preview result.</param>
/// <param name="ExpectedVersion">The revision the caller expects before applying the update.</param>
/// <param name="ActiveVersion">The active version included in this configuration preview result.</param>
/// <param name="PersistedVersion">The persisted version included in this configuration preview result.</param>
/// <param name="Normalized">The normalized included in this configuration preview result.</param>
/// <param name="Changes">The changes included in this configuration preview result.</param>
/// <param name="Errors">The errors included in this configuration preview result.</param>
public sealed record ConfigurationPreviewResult(bool Valid, long ExpectedVersion, long ActiveVersion, long PersistedVersion,
    ConfigurationChangeRequest? Normalized, IReadOnlyList<ConfigurationChange> Changes, IReadOnlyList<string> Errors)
{
    public IReadOnlyDictionary<string, IReadOnlyList<WafRuleExclusion>> WafExclusions { get; init; } = new Dictionary<string, IReadOnlyList<WafRuleExclusion>>();
}

/// <summary>
/// Defines the operations that callers use for configuration change service.
/// </summary>
public interface IConfigurationChangeService
{
    /// <summary>
    /// Shows the result of configuration without applying changes.
    /// </summary>
    /// <param name="request">The request used for configuration change.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<ConfigurationPreviewResult> PreviewConfigurationAsync(ConfigurationChangeRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies configuration to the current operation.
    /// </summary>
    /// <param name="request">The request used for configuration change.</param>
    /// <param name="idempotencyKey">The key the caller reuses when retrying the same mutation.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> ApplyConfigurationAsync(ConfigurationChangeRequest request, string idempotencyKey, CancellationToken cancellationToken = default);
}
