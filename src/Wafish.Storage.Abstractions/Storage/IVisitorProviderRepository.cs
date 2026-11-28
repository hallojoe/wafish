namespace Wafish.Storage;

/// <summary>Optional provider drafts and immutable generation history. Documents contain references, never credentials.</summary>
public interface IVisitorProviderRepository
{
    Task<VisitorProviderDocument> ReadAsync(string scope, CancellationToken cancellationToken = default);
    Task<bool> SaveAsync(string scope, VisitorProviderDocument document, long expectedRevision, string actor, CancellationToken cancellationToken = default);
}
public sealed record VisitorProviderDocument(long Revision, string Json);
