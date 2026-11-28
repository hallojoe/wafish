using System.Text.Json.Serialization;
namespace Wafish.Storage;

public sealed record VisitorAccountLookup(string Site, string Account);
public sealed record VisitorAccountSnapshot(VisitorAccount Account, VisitorIdentity[] Identities);
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VisitorAccountMutationKind { Link, Unlink }
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VisitorAccountMutationOutcome { Applied, Conflict, NotFound, AlreadyLinked, LastIdentity, Capacity }
public sealed record VisitorAccountMutation(string OperationId, VisitorAccountMutationKind Kind, string Site, string Account,
    long ExpectedRevision, VisitorIdentity Identity);
public sealed record VisitorAccountMutationResult(VisitorAccountMutationOutcome Outcome, VisitorAccountSnapshot? Snapshot);

/// <summary>Optional account linking with atomic revision checks and idempotent mutation receipts.</summary>
public interface IVisitorAccountLinkRepository
{
    Task<VisitorAccountSnapshot?> ReadAsync(string site, string account, CancellationToken cancellationToken = default);
    Task<VisitorAccountMutationResult> ApplyAsync(VisitorAccountMutation mutation, CancellationToken cancellationToken = default);
}
