namespace Wafish.Storage;

/// <summary>
/// Repository for AI-generated analysis results (log summaries, anomaly detections, suggestions).
/// </summary>
public interface IAIAnalysisRepository
{
    /// <summary>
    /// Save an analysis result.
    /// </summary>
    /// <param name="entry">The entry to persist.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task SaveAnalysisAsync(AIAnalysisEntry entry, CancellationToken ct = default);

    /// <summary>
    /// Return 1–500 analysis results by insertion ID descending.
    /// </summary>
    /// <param name="maxCount">The max count used for iai analysis.</param>
    /// <param name="analysisType">The optional analysis type for this operation.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<AIAnalysisEntry>> GetRecentAsync(int maxCount = 20, string? analysisType = null, CancellationToken ct = default);

    /// <summary>
    /// Return 1–500 results with the minimum severity, ordered by severity descending, then insertion ID descending.
    /// </summary>
    /// <param name="minSeverity">The min severity used for iai analysis.</param>
    /// <param name="maxCount">The max count used for iai analysis.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<AIAnalysisEntry>> GetBySeverityAsync(int minSeverity, int maxCount = 20, CancellationToken ct = default);

    /// <summary>
    /// Delete analysis results older than the specified time.
    /// </summary>
    /// <param name="cutoff">The cutoff used for iai analysis.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task PurgeOlderThanAsync(DateTime cutoff, CancellationToken ct = default);

    /// <summary>
    /// Delete a specific analysis result by ID.
    /// </summary>
    /// <param name="id">The ID used for iai analysis.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task DeleteByIdAsync(long id, CancellationToken ct = default);
}

/// <summary>
/// An AI-generated analysis entry.
/// </summary>
public class AIAnalysisEntry
{
    public long Id { get; set; }
    public string AnalysisType { get; set; } = ""; // log_summary / anomaly / suggestion
    public string Content { get; set; } = "";
    public int Severity { get; set; }
    public string? RelatedRoutes { get; set; }
    public string? RelatedClusters { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
