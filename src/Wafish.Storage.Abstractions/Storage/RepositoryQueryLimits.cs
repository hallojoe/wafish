namespace Wafish.Storage;

/// <summary>
/// Shared bounds for history and log queries. These bounds do not change retention operations.
/// </summary>
public static class RepositoryQueryLimits
{
    public const int MaximumPageSize = 500;
    public const int MaximumFilterLength = 1024;

    /// <summary>
    /// Handles limit repository query limits.
    /// </summary>
    /// <param name="requested">The requested used for repository query limits.</param>
    public static int Limit(int requested) => Math.Clamp(requested, 1, MaximumPageSize);

    /// <summary>
    /// Handles offset repository query limits.
    /// </summary>
    /// <param name="page">The page used for repository query limits.</param>
    /// <param name="pageSize">The page size used for repository query limits.</param>
    public static long Offset(int page, int pageSize) => ((long)Math.Max(1, page) - 1) * Limit(pageSize);

    /// <summary>
    /// Validates filter before it is used.
    /// </summary>
    /// <param name="value">The value to check before use.</param>
    /// <param name="parameterName">The parameter name to check before use.</param>
    public static void ValidateFilter(string? value, string parameterName)
    {
        if (value?.Length > MaximumFilterLength)
        {
            throw new ArgumentException($"Filter must not exceed {MaximumFilterLength} characters.", parameterName);
        }
    }
}
