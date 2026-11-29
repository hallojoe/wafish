namespace Wafish.Storage;

/// <summary>
/// Optional provider drafts and immutable generation history. Documents contain references, never credentials.
/// </summary>
public interface IVisitorProviderRepository
{
    /// <summary>
    /// Reads visitor provider for the current operation.
    /// </summary>
    /// <param name="scope">The scope used for visitor provider.</param>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    Task<VisitorProviderDocument> ReadAsync(string scope, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves visitor provider for later use.
    /// </summary>
    /// <param name="scope">The scope to persist.</param>
    /// <param name="document">The document to persist.</param>
    /// <param name="expectedRevision">The revision the caller expects before applying the update.</param>
    /// <param name="actor">The actor to persist.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    Task<bool> SaveAsync(string scope, VisitorProviderDocument document, long expectedRevision, string actor, CancellationToken cancellationToken = default);
}
/// <summary>
/// Stores the versioned visitor provider profile as a repository document.
/// </summary>
/// <param name="Revision">The revision included in this visitor provider document.</param>
/// <param name="Json">The JSON included in this visitor provider document.</param>
public sealed record VisitorProviderDocument(long Revision, string Json);
