using System.Globalization;
namespace Wafish.Storage.Sqlite;

/// <summary>
/// Coordinates storage timestamp operations for SQLite storage.
/// </summary>
internal static class StorageTimestamp
{
    // Legacy values without offsets are interpreted as UTC, never as the machine's local zone.
    /// <summary>
    /// Formats storage timestamp for output.
    /// </summary>
    /// <param name="value">The value used for storage timestamp.</param>
    public static string Format(DateTime value) => (value.Kind == DateTimeKind.Unspecified
        ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime()).ToString("O", CultureInfo.InvariantCulture);

    /// <summary>
    /// Converts storage timestamp to the expected form.
    /// </summary>
    /// <param name="value">The value used for storage timestamp.</param>
    public static string Normalize(string value) => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant)
        ? instant.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) : value;
}
