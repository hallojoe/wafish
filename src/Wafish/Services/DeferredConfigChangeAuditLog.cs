using Wafish.Models;
namespace Wafish.Services;

/// <summary>
/// Buffers audit events until the surrounding configuration mutation commits.
/// </summary>
/// <param name="inner">The inner included in this deferred config change audit log.</param>
internal sealed class DeferredConfigChangeAuditLog(IConfigChangeAuditLog inner) : IConfigChangeAuditLog
{
    private readonly AsyncLocal<List<Action>?> _pending = new();

    /// <summary>
    /// Starts buffering audit entries until the caller finishes the configuration change.
    /// </summary>
    public void Begin() => _pending.Value = [];

    /// <summary>
    /// Clears buffered audit entries when the configuration change is abandoned.
    /// </summary>
    public void Discard() => _pending.Value = null;

    /// <summary>
    /// Publishes buffered audit entries after the configuration change succeeds.
    /// </summary>
    public void Commit()
    {
        var pending = _pending.Value;
        Discard();
        if (pending != null)
        {
            foreach (var record in pending)
            {
                record();
            }
        }
    }

    /// <inheritdoc/>
    public void RecordSuccess(string action, string target, string? operatorName = null, string? clientIp = null,
        object? before = null, object? after = null)
    {
        void Record() => inner.RecordSuccess(action, target, operatorName, clientIp, before, after);
        if (_pending.Value is { } pending)
        {
            pending.Add(Record);
        }
        else
        {
            Record();
        }
    }
    public event Action<string, string, string?, object?>? OnConfigChanged
    { add => inner.OnConfigChanged += value; remove => inner.OnConfigChanged -= value; }

    /// <inheritdoc/>
    public void Record(ConfigChangeAudit entry) => inner.Record(entry);

    /// <inheritdoc/>
    public void RecordFailure(string action, string target, string errorMessage, string? operatorName = null)
        => inner.RecordFailure(action, target, errorMessage, operatorName);

    /// <inheritdoc/>
    public IReadOnlyList<ConfigChangeAudit> GetRecent(int count = 50) => inner.GetRecent(count);

    /// <inheritdoc/>
    public (IReadOnlyList<ConfigChangeAudit> Entries, int Total) GetPage(int page = 1, int pageSize = 50, string? action = null)
        => inner.GetPage(page, pageSize, action);
    public int Count => inner.Count;
    public long EvictedCount => inner.EvictedCount;

    /// <inheritdoc/>
    public bool TryDequeuePendingNotification(out PendingNotification notification) => inner.TryDequeuePendingNotification(out notification);

    /// <inheritdoc/>
    public void InvokeOnConfigChanged(string eventType, string target, string? @operator, object? details)
        => inner.InvokeOnConfigChanged(eventType, target, @operator, details);
}
