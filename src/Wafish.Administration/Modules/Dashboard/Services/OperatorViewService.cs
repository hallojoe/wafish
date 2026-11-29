using Wafish.Storage;

namespace Wafish.Dashboard.Modules.Dashboard.Services;

/// <summary>
/// Optional private preferences. These writes do not publish gateway configuration.
/// </summary>
public interface IOperatorViewService
{
    bool IsAvailable { get; }

    /// <summary>
    /// Lists the available operator view.
    /// </summary>
    /// <param name="owner">The owner used for operator view.</param>
    /// <param name="workspace">The workspace used for operator view.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<IReadOnlyList<OperatorView>> ListAsync(string owner, string workspace, CancellationToken cancellationToken);

    /// <summary>
    /// Saves operator view for later use.
    /// </summary>
    /// <param name="owner">The owner to persist.</param>
    /// <param name="view">The view to persist.</param>
    /// <param name="expectedRevision">The revision the caller expects before applying the update.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    Task<OperatorViewWriteResult> SaveAsync(string owner, OperatorView view, long expectedRevision, CancellationToken cancellationToken);

    /// <summary>
    /// Removes operator view from the current data.
    /// </summary>
    /// <param name="owner">The owner used for operator view.</param>
    /// <param name="workspace">The workspace used for operator view.</param>
    /// <param name="id">The ID used for operator view.</param>
    /// <param name="expectedRevision">The revision the caller expects before applying the update.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<OperatorViewWriteResult> DeleteAsync(string owner, string workspace, Guid id, long expectedRevision, CancellationToken cancellationToken);
}

/// <summary>
/// Reads and writes saved dashboard views scoped to the current operator.
/// </summary>
/// <param name="repositories">The repositories included in this operator view.</param>
internal sealed class OperatorViewService(IEnumerable<IOperatorViewRepository> repositories) : IOperatorViewService
{
    private readonly IOperatorViewRepository? _repository = repositories.LastOrDefault();
    public bool IsAvailable => _repository is not null;
    private IOperatorViewRepository Repository => _repository ?? throw new InvalidOperationException("Operator view persistence is unavailable.");

    /// <inheritdoc/>
    public Task<IReadOnlyList<OperatorView>> ListAsync(string owner, string workspace, CancellationToken cancellationToken) => Repository.ListAsync(owner, workspace, cancellationToken);

    /// <inheritdoc/>
    public Task<OperatorViewWriteResult> SaveAsync(string owner, OperatorView view, long expectedRevision, CancellationToken cancellationToken)
    {
        if (!OperatorViewRules.IsValid(view) || expectedRevision < 0 || expectedRevision == long.MaxValue)
        {
            throw new ArgumentException("Invalid operator view.");
        }

        return Repository.SaveAsync(owner, view with { Settings = view.Settings with { Columns = view.Settings.Columns.ToArray() } }, expectedRevision, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<OperatorViewWriteResult> DeleteAsync(string owner, string workspace, Guid id, long expectedRevision, CancellationToken cancellationToken) =>
        Repository.DeleteAsync(owner, workspace, id, expectedRevision, cancellationToken);
}
