namespace Wafish.Dashboard.Infrastructure.Deployment;

/// <summary>
/// Tracks runtime configuration changes that require a process restart to take effect.
/// </summary>
public sealed class DeploymentRestartState
{
    private readonly object _lock = new();
    private readonly Dictionary<string, RestartRequiredReason> _reasons = new(StringComparer.OrdinalIgnoreCase);

    public bool IsRestartRequired
    {
        get
        {
            lock (_lock)
            {
                return _reasons.Count > 0;
            }
        }
    }

    /// <summary>
    /// Returns reasons for the current operation.
    /// </summary>
    public IReadOnlyList<RestartRequiredReason> GetReasons()
    {
        lock (_lock)
        {
            return _reasons.Values
                .OrderByDescending(r => r.DetectedAt)
                .ToList()
                .AsReadOnly();
        }
    }

    /// <summary>
    /// Handles mark restart required.
    /// </summary>
    /// <param name="key">The key used for deployment restart state.</param>
    /// <param name="title">The title used for deployment restart state.</param>
    /// <param name="message">The diagnostic or user-facing text to report.</param>
    /// <param name="configPath">The config path used for deployment restart state.</param>
    public void MarkRestartRequired(string key, string title, string message, string configPath)
    {
        lock (_lock)
        {
            _reasons[key] = new RestartRequiredReason
            {
                Key = key,
                Title = title,
                Message = message,
                ConfigPath = configPath,
                DetectedAt = DateTime.Now
            };
        }
    }
}

/// <summary>
/// Explains which configuration change requires the gateway host to restart.
/// </summary>
public sealed class RestartRequiredReason
{
    public string Key { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string ConfigPath { get; init; } = string.Empty;
    public DateTime DetectedAt { get; init; }
}
