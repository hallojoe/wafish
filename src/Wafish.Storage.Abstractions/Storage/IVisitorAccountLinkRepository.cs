using System.Text.Json.Serialization;
namespace Wafish.Storage;

/// <summary>
/// Groups the values that describe visitor account lookup.
/// </summary>
/// <param name="Site">The site included in this visitor account lookup.</param>
/// <param name="Account">The account included in this visitor account lookup.</param>
public sealed record VisitorAccountLookup(string Site, string Account);
/// <summary>
/// Captures visitor account state at a point in time.
/// </summary>
/// <param name="Account">The account included in this visitor account snapshot.</param>
/// <param name="Identities">The identities included in this visitor account snapshot.</param>
public sealed record VisitorAccountSnapshot(VisitorAccount Account, VisitorIdentity[] Identities);
/// <summary>
/// Lists the supported values for visitor account mutation kind.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VisitorAccountMutationKind { Link, Unlink }
/// <summary>
/// Lists the supported values for visitor account mutation outcome.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VisitorAccountMutationOutcome { Applied, Conflict, NotFound, AlreadyLinked, LastIdentity, Capacity }
/// <summary>
/// Groups the values that describe visitor account mutation.
/// </summary>
/// <param name="OperationId">The operation ID included in this visitor account mutation.</param>
/// <param name="Kind">The kind included in this visitor account mutation.</param>
/// <param name="Site">The site included in this visitor account mutation.</param>
/// <param name="Account">The account included in this visitor account mutation.</param>
/// <param name="ExpectedRevision">The revision the caller expects before applying the update.</param>
/// <param name="Identity">The identity included in this visitor account mutation.</param>
public sealed record VisitorAccountMutation(string OperationId, VisitorAccountMutationKind Kind, string Site, string Account,
    long ExpectedRevision, VisitorIdentity Identity);
/// <summary>
/// Reports the outcome of the visitor account mutation operation.
/// </summary>
/// <param name="Outcome">The outcome included in this visitor account mutation result.</param>
/// <param name="Snapshot">The snapshot included in this visitor account mutation result.</param>
public sealed record VisitorAccountMutationResult(VisitorAccountMutationOutcome Outcome, VisitorAccountSnapshot? Snapshot);

/// <summary>
/// Optional account linking with atomic revision checks and idempotent mutation receipts.
/// </summary>
public interface IVisitorAccountLinkRepository
{
    /// <summary>
    /// Reads visitor account link for the current operation.
    /// </summary>
    /// <param name="site">The site used for visitor account link.</param>
    /// <param name="account">The account used for visitor account link.</param>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    Task<VisitorAccountSnapshot?> ReadAsync(string site, string account, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies visitor account link to the current operation.
    /// </summary>
    /// <param name="mutation">The mutation used for visitor account link.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<VisitorAccountMutationResult> ApplyAsync(VisitorAccountMutation mutation, CancellationToken cancellationToken = default);
}
