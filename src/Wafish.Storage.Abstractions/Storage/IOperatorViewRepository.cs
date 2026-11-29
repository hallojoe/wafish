using System.Text.Json.Serialization;

namespace Wafish.Storage;

/// <summary>
/// Optional persistence for private operator preferences. Owners are opaque, authenticated identity hashes.
/// </summary>
public interface IOperatorViewRepository
{
    /// <summary>
    /// Returns the owner's views for one workspace, ordered by name and identifier. Observes caller cancellation.
    /// </summary>
    /// <param name="owner">The owner used for operator view.</param>
    /// <param name="workspace">The workspace used for operator view.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<IReadOnlyList<OperatorView>> ListAsync(string owner, string workspace, CancellationToken cancellationToken = default);
    /// <summary>
    /// Atomically saves a validated view at the expected revision. Zero creates; positive revisions update.
    /// </summary>
    /// <param name="owner">The owner to persist.</param>
    /// <param name="view">The view to persist.</param>
    /// <param name="expectedRevision">The revision the caller expects before applying the update.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    Task<OperatorViewWriteResult> SaveAsync(string owner, OperatorView view, long expectedRevision, CancellationToken cancellationToken = default);
    /// <summary>
    /// Deletes only an owned view at the expected revision. Missing views return NotFound.
    /// </summary>
    /// <param name="owner">The owner used for operator view.</param>
    /// <param name="workspace">The workspace used for operator view.</param>
    /// <param name="id">The ID used for operator view.</param>
    /// <param name="expectedRevision">The revision the caller expects before applying the update.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<OperatorViewWriteResult> DeleteAsync(string owner, string workspace, Guid id, long expectedRevision, CancellationToken cancellationToken = default);
}

/// <summary>
/// Explicit preferences only. Contains no credentials, row data, request headers, or session tokens.
/// </summary>
/// <param name="Search">The search included in this operator view settings.</param>
/// <param name="Filter">The filter included in this operator view settings.</param>
/// <param name="Route">The route included in this operator view settings.</param>
/// <param name="MinimumStatus">The minimum status included in this operator view settings.</param>
/// <param name="Historical">The historical included in this operator view settings.</param>
/// <param name="Columns">The columns included in this operator view settings.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OperatorViewSettings(string Search, string Filter, string Route, int? MinimumStatus, bool Historical, string[] Columns);
/// <summary>
/// A named private view. Revision zero is reserved for a new view.
/// </summary>
/// <param name="Id">The ID included in this operator view.</param>
/// <param name="Workspace">The workspace included in this operator view.</param>
/// <param name="Name">The name included in this operator view.</param>
/// <param name="Settings">The settings included in this operator view.</param>
/// <param name="IsDefault">The is default included in this operator view.</param>
/// <param name="Revision">The revision included in this operator view.</param>
public sealed record OperatorView(Guid Id, string Workspace, string Name, OperatorViewSettings Settings, bool IsDefault, long Revision);
/// <summary>
/// Lists the supported values for operator view write outcome.
/// </summary>
public enum OperatorViewWriteOutcome { Saved, Deleted, Conflict, NameConflict, NotFound, Capacity }
/// <summary>
/// Reports the outcome of the operator view write operation.
/// </summary>
/// <param name="Outcome">The outcome included in this operator view write result.</param>
/// <param name="View">The optional view for this operation.</param>
public sealed record OperatorViewWriteResult(OperatorViewWriteOutcome Outcome, OperatorView? View = null);

/// <summary>
/// Shared bounds for optional providers and administration clients.
/// </summary>
public static class OperatorViewRules
{
    public const int MaximumPerOwner = 50;
    public const int MaximumTotal = 4096;

    /// <summary>
    /// Tests for the owner condition.
    /// </summary>
    /// <param name="owner">The owner used for operator view rules.</param>
    public static bool IsOwner(string? owner) => owner is { Length: 64 } && owner.All(char.IsAsciiHexDigit);

    /// <summary>
    /// Tests for the workspace condition.
    /// </summary>
    /// <param name="value">The value used for operator view rules.</param>
    public static bool IsWorkspace(string? value) => value is { Length: >= 1 and <= 64 } && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    /// <summary>
    /// Checks whether the current value is valid.
    /// </summary>
    /// <param name="view">The view used for operator view rules.</param>
    public static bool IsValid(OperatorView? view) => view is { Id: var id, Name: { Length: >= 1 and <= 64 } name, Revision: >= 0, Settings: { } settings } &&
        id != Guid.Empty && IsWorkspace(view.Workspace) && !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl) &&
        settings.Search is { Length: <= 256 } && !settings.Search.Any(char.IsControl) && settings.Filter is { Length: <= 256 } && settings.Route is { Length: <= 128 } &&
        !settings.Filter.Any(char.IsControl) && !settings.Route.Any(char.IsControl) &&
        settings.MinimumStatus is null or >= 100 and <= 599 && settings.Columns is { Length: >= 1 and <= 32 } columns &&
        columns.All(column => column is { Length: >= 1 and <= 64 } && column.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')) &&
        columns.Distinct(StringComparer.Ordinal).Count() == columns.Length;
}
