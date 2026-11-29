using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace Wafish.Dashboard.Infrastructure.Auth;

/// <summary>
/// Loads one signing key for all control-plane transports.
/// </summary>
public sealed class JwtSecretProvider
{
    private readonly string _filePath;
    private readonly object _sync = new();
    private string? _cachedSecret;

    /// <summary>
    /// Creates an instance of <see cref="JwtSecretProvider"/> with the supplied inputs.
    /// </summary>
    /// <param name="env">The env used for JWT secret provider.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public JwtSecretProvider(IWebHostEnvironment env, ILogger<JwtSecretProvider> logger)
        => _filePath = Path.Combine(env.ContentRootPath, "Data", ".jwt-secret");

    /// <summary>
    /// Returns secret for the current operation.
    /// </summary>
    /// <param name="configuredSecret">The configured secret used for JWT secret provider.</param>
    public string GetSecret(string? configuredSecret)
    {
        lock (_sync)
        {
            if (!string.IsNullOrWhiteSpace(configuredSecret))
            {
                return Validate(configuredSecret);
            }

            return _cachedSecret ??= LoadOrCreateSecret();
        }
    }

    /// <summary>
    /// Loads or create secret for the current operation.
    /// </summary>
    private string LoadOrCreateSecret()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        if (File.Exists(_filePath))
        {
            return ReadSecret();
        }

        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var temporary = _filePath + "." + Guid.NewGuid().ToString("N");

        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(stream, new { secret, generatedAt = DateTime.UtcNow });
                stream.Flush(flushToDisk: true);
            }
            try
            {
                File.Move(temporary, _filePath);
            }
            catch (IOException) when (File.Exists(_filePath))
            {
                return ReadSecret();
            }

            return secret;
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    /// <summary>
    /// Reads secret for the current operation.
    /// </summary>
    private string ReadSecret()
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        using var document = JsonDocument.Parse(File.ReadAllText(_filePath));
        return Validate(document.RootElement.GetProperty("secret").GetString());
    }

    /// <summary>
    /// Checks the supplied secret before it is used by JWT secret provider.
    /// </summary>
    /// <param name="secret">The secret to check before use.</param>
    private static string Validate(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || Encoding.UTF8.GetByteCount(secret) < 32)
        {
            throw new InvalidOperationException("The JWT signing key must contain at least 32 bytes.");
        }

        return secret;
    }
}
