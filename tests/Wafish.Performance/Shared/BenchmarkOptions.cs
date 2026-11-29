namespace Wafish.Performance;

/// <summary>
/// Holds the settings that control benchmark.
/// </summary>
internal static class BenchmarkOptions
{
    /// <summary>
    /// Reads benchmark options for the current operation.
    /// </summary>
    /// <param name="args">The args used for benchmark options.</param>
    /// <param name="name">The name used for benchmark options.</param>
    /// <param name="fallback">The fallback used for benchmark options.</param>
    public static string Read(string[] args, string name, string fallback)
    {
        var prefix = name + "=";
        var inline = args.FirstOrDefault(value => value.StartsWith(prefix, StringComparison.Ordinal));
        if (inline is not null)
        {
            return inline[prefix.Length..];
        }

        var index = Array.IndexOf(args, name);
        if (index < 0)
        {
            return fallback;
        }

        if (index + 1 == args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException(name + " requires a value.");
        }

        return args[index + 1];
    }

    /// <summary>
    /// Handles loopback address.
    /// </summary>
    /// <param name="value">The value used for benchmark options.</param>
    /// <param name="name">The name used for benchmark options.</param>
    /// <param name="scheme">The scheme used for benchmark options.</param>
    public static Uri LoopbackAddress(string value, string name, string scheme = "http")
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != scheme || !uri.IsLoopback ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/")
        {
            throw new ArgumentException(name + " requires a matching HTTP(S) loopback origin without credentials, a path, query, or fragment.");
        }

        return uri;
    }
}
