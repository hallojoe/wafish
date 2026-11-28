namespace Wafish.Storage;

/// <summary>Optional single-controller storage. Writes compare the revision and append an audit atomically.</summary>
public interface IControllerRepository
{
    Task<ControllerDocument> ReadAsync(CancellationToken cancellationToken = default);
    Task<bool> WriteAsync(ControllerDocument document, long expectedRevision, string actor, string operation, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ControllerObservation>> ObservationsAsync(CancellationToken cancellationToken = default);
    Task<bool> ReportAsync(ControllerObservation report, long expectedConfigurationRevision, long expectedObservation, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ControllerAudit>> AuditAsync(CancellationToken cancellationToken = default);
}

public sealed record ControllerDocument(long Revision, string Json);
public sealed record ControllerAudit(long Revision, string Actor, string Operation, DateTimeOffset Timestamp);

public sealed record ControllerObservation(string Gateway, long Revision, long Desired, long Downloaded, long Active, DateTimeOffset Seen, string Outcome);
