using Wafish.Models;

namespace Wafish.Services;

/// <summary>
/// Interface for recording gateway configuration change audit entries.
/// Inherits <see cref="IConfigChangeNotifier"/> for event-based notification.
/// </summary>
public interface IConfigChangeAuditLog : IConfigChangeNotifier
{
    /// <summary>
    /// Record a configuration change audit entry.
    /// </summary>
    /// <param name="entry">The entry used for config change audit log.</param>
    void Record(ConfigChangeAudit entry);

    /// <summary>
    /// Record a successful configuration change.
    /// </summary>
    /// <param name="action">The action used for config change audit log.</param>
    /// <param name="target">The target used for config change audit log.</param>
    /// <param name="operatorName">The optional operator name for this operation.</param>
    /// <param name="clientIp">The optional client IP for this operation.</param>
    /// <param name="before">The optional before for this operation.</param>
    /// <param name="after">The optional after for this operation.</param>
    void RecordSuccess(string action, string target, string? operatorName = null, string? clientIp = null,
        object? before = null, object? after = null);

    /// <summary>
    /// Record a failed configuration change.
    /// </summary>
    /// <param name="action">The action used for config change audit log.</param>
    /// <param name="target">The target used for config change audit log.</param>
    /// <param name="errorMessage">The error message used for config change audit log.</param>
    /// <param name="operatorName">The optional operator name for this operation.</param>
    void RecordFailure(string action, string target, string errorMessage, string? operatorName = null);

    /// <summary>
    /// Get recent audit entries (newest first).
    /// </summary>
    /// <param name="count">The count used for config change audit log.</param>
    IReadOnlyList<ConfigChangeAudit> GetRecent(int count = 50);

    /// <summary>
    /// Get paged audit entries (newest first) and total matching count.
    /// </summary>
    /// <param name="page">The page used for config change audit log.</param>
    /// <param name="pageSize">The page size used for config change audit log.</param>
    /// <param name="action">The optional action for this operation.</param>
    (IReadOnlyList<ConfigChangeAudit> Entries, int Total) GetPage(int page = 1, int pageSize = 50, string? action = null);

    /// <summary>
    /// Get total entries currently stored.
    /// </summary>
    int Count { get; }

    /// <summary>
    /// Get total evicted entries.
    /// </summary>
    long EvictedCount { get; }

    /// <summary>
    /// Called by the background dispatcher to drain pending notifications.
    /// Returns false when the queue is empty.
    /// </summary>
    /// <param name="notification">Receives the notification when the operation succeeds.</param>
    bool TryDequeuePendingNotification(out PendingNotification notification);

    /// <summary>
    /// Called by the background dispatcher to fire an event.
    /// </summary>
    /// <param name="eventType">The event type used for config change audit log.</param>
    /// <param name="target">The target used for config change audit log.</param>
    /// <param name="operator">The operator used for config change audit log.</param>
    /// <param name="details">The details used for config change audit log.</param>
    void InvokeOnConfigChanged(string eventType, string target, string? @operator, object? details);
}

/// <summary>
/// Queued notification awaiting dispatch by the background service.
/// </summary>
public readonly struct PendingNotification
{
    public string EventType { get; init; }
    public string Target { get; init; }
    public string? Operator { get; init; }
    public object? Details { get; init; }
}
