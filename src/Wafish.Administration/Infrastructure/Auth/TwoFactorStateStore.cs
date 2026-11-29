using System.Text.Json;

namespace Wafish.Dashboard.Infrastructure.Auth;

/// <summary>
/// Atomic, private persistence for the dashboard's single-account TOTP state.
/// </summary>
public static class TwoFactorStateStore
{
    private static readonly object Sync = new();

    /// <summary>
    /// Groups the state that the two factor state store manages together.
    /// </summary>
    /// <param name="Enabled">Whether to enable state.</param>
    /// <param name="Secret">The secret included in this state.</param>
    public sealed record State([property: System.Text.Json.Serialization.JsonRequired] bool Enabled, [property: System.Text.Json.Serialization.JsonRequired] string? Secret);

    /// <summary>
    /// Reads two factor state store for the current operation.
    /// </summary>
    /// <param name="path">The path used for two factor state store.</param>
    /// <param name="fallback">The fallback used for two factor state store.</param>
    public static State Read(string path, State fallback)
    {
        lock (Sync)
        {
            string json;

            try
            {
                json = File.ReadAllText(path);
            }
            catch (FileNotFoundException)
            {
                return fallback;
            }
            catch (DirectoryNotFoundException)
            {
                return fallback;
            }

            var state = JsonSerializer.Deserialize<State>(json) ?? throw new InvalidDataException("Invalid two-factor state.");
            if (state.Enabled && string.IsNullOrWhiteSpace(state.Secret))
            {
                throw new InvalidDataException("Missing two-factor secret.");
            }

            return state;
        }
    }

    /// <summary>
    /// Writes two factor state store to the supplied destination.
    /// </summary>
    /// <param name="path">The path used for two factor state store.</param>
    /// <param name="state">The state used for two factor state store.</param>
    public static void Write(string path, State state)
    {
        lock (Sync)
        {
            path = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var temporary = Path.Combine(directory, ".twofactor-" + Guid.NewGuid().ToString("N") + ".tmp");

            try
            {
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                using (var stream = new FileStream(temporary, options))
                {
                    JsonSerializer.Serialize(stream, state);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }
    }
}
