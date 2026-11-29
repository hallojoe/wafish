namespace Wafish.Storage;

/// <summary>
/// Stores reference-only media source drafts and activation receipts using optimistic concurrency.
/// </summary>
public interface IMediaSourceRepository
{
    /// <summary>
    /// Read the document at its current revision. An empty scope starts at revision zero.
    /// </summary>
    /// <param name="scope">The local host or deployment group.</param>
    /// <param name="token">Cancels the storage operation.</param>
    Task<MediaSourceDocument> ReadAsync(string scope, CancellationToken token);
    /// <summary>
    /// Commit a document and audit event. Return false on a revision conflict.
    /// </summary>
    /// <param name="scope">The local host or deployment group.</param>
    /// <param name="expectedRevision">The revision observed when editing began.</param>
    /// <param name="json">The draft and active source references.</param>
    /// <param name="actor">The authenticated operator.</param>
    /// <param name="operation">The action recorded in the audit log.</param>
    /// <param name="token">Cancels the storage operation.</param>
    Task<bool> WriteAsync(string scope, long expectedRevision, string json, string actor, string operation, CancellationToken token);
}

/// <summary>
/// Contains the saved draft and active source references at a storage revision.
/// </summary>
public sealed record MediaSourceDocument(long Revision, string Json);
