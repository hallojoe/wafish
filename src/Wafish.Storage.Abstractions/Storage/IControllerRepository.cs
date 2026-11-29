namespace Wafish.Storage;

/// <summary>
/// Optional single-controller storage. Writes compare the revision and append an audit atomically.
/// </summary>
public interface IControllerRepository
{
    /// <summary>
    /// Reads controller for the current operation.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    Task<ControllerDocument> ReadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes controller to the supplied destination.
    /// </summary>
    /// <param name="document">The document used for controller.</param>
    /// <param name="expectedRevision">The revision the caller expects before applying the update.</param>
    /// <param name="actor">The actor used for controller.</param>
    /// <param name="operation">The operation used for controller.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    Task<bool> WriteAsync(ControllerDocument document, long expectedRevision, string actor, string operation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Handles observations controller.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<IReadOnlyList<ControllerObservation>> ObservationsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks the conditions for report controller.
    /// </summary>
    /// <param name="report">The report used for controller.</param>
    /// <param name="expectedConfigurationRevision">The expected configuration revision used for controller.</param>
    /// <param name="expectedObservation">The expected observation used for controller.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<bool> ReportAsync(ControllerObservation report, long expectedConfigurationRevision, long expectedObservation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records audit details for controller.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<IReadOnlyList<ControllerAudit>> AuditAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Groups the values that describe controller document.
/// </summary>
/// <param name="Revision">The revision included in this controller document.</param>
/// <param name="Json">The JSON included in this controller document.</param>
public sealed record ControllerDocument(long Revision, string Json);
/// <summary>
/// Groups the values that describe controller audit.
/// </summary>
/// <param name="Revision">The revision included in this controller audit.</param>
/// <param name="Actor">The actor included in this controller audit.</param>
/// <param name="Operation">The operation included in this controller audit.</param>
/// <param name="Timestamp">The recorded time for this value.</param>
public sealed record ControllerAudit(long Revision, string Actor, string Operation, DateTimeOffset Timestamp);

/// <summary>
/// Groups the values that describe controller observation.
/// </summary>
/// <param name="Gateway">The gateway included in this controller observation.</param>
/// <param name="Revision">The revision included in this controller observation.</param>
/// <param name="Desired">The desired included in this controller observation.</param>
/// <param name="Downloaded">The downloaded included in this controller observation.</param>
/// <param name="Active">The active included in this controller observation.</param>
/// <param name="Seen">The seen included in this controller observation.</param>
/// <param name="Outcome">The outcome included in this controller observation.</param>
public sealed record ControllerObservation(string Gateway, long Revision, long Desired, long Downloaded, long Active, DateTimeOffset Seen, string Outcome);
