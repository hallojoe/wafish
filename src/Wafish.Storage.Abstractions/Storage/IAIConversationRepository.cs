namespace Wafish.Storage;

/// <summary>
/// Repository for AI conversation history persistence.
/// </summary>
public interface IAIConversationRepository
{
    /// <summary>
    /// Save a single conversation message.
    /// </summary>
    /// <param name="entry">The entry to persist.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task SaveMessageAsync(AIConversationEntry entry, CancellationToken ct = default);

    /// <summary>
    /// Return the most recent 1–500 messages for a session, ordered by insertion ID ascending.
    /// </summary>
    /// <param name="sessionId">The session ID used for iai conversation.</param>
    /// <param name="maxCount">The max count used for iai conversation.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<AIConversationEntry>> GetSessionMessagesAsync(string sessionId, int maxCount = 20, CancellationToken ct = default);

    /// <summary>
    /// Return 1–500 sessions by last activity descending, then session ID descending.
    /// </summary>
    /// <param name="maxCount">The max count used for iai conversation.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task<IReadOnlyList<AISessionSummary>> ListSessionsAsync(int maxCount = 50, CancellationToken ct = default);

    /// <summary>
    /// Delete a session and all its messages.
    /// </summary>
    /// <param name="sessionId">The session ID used for iai conversation.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task DeleteSessionAsync(string sessionId, CancellationToken ct = default);

    /// <summary>
    /// Delete messages older than the specified time.
    /// </summary>
    /// <param name="cutoff">The cutoff used for iai conversation.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task PurgeOlderThanAsync(DateTime cutoff, CancellationToken ct = default);
}

/// <summary>
/// A single conversation message entry.
/// </summary>
public class AIConversationEntry
{
    public long Id { get; set; }
    public string SessionId { get; set; } = "";
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
    public string? FunctionCalls { get; set; }
    public string? ToolCallId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// Summary of an AI chat session.
/// </summary>
public class AISessionSummary
{
    public string SessionId { get; set; } = "";
    public int MessageCount { get; set; }
    public DateTime LastActivity { get; set; }
}
