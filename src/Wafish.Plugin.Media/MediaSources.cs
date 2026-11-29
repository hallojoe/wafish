using System.Collections.Frozen;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace Wafish.Plugin.Media;

/// <summary>
/// Selects a host-approved storage profile and an optional directory within it.
/// </summary>
public sealed record MediaSource(string Name, string Profile, string Prefix = "");

/// <summary>
/// Describes the immutable properties used to serve one version of an object.
/// </summary>
public sealed record MediaProperties(long Length, string ContentType, string ETag, DateTimeOffset LastModified);

/// <summary>
/// Reads objects and signs temporary links within one host-configured bucket or container.
/// </summary>
public interface IMediaOrigin : IDisposable
{
    /// <summary>
    /// Read the length, content type, ETag, and modification time.
    /// </summary>
    /// <param name="key">The object key within the configured bucket or container.</param>
    /// <param name="token">Cancels the storage operation.</param>
    Task<MediaProperties> DescribeAsync(string key, CancellationToken token);
    /// <summary>
    /// Open a bounded read against the version returned by the metadata request. The caller disposes the stream.
    /// </summary>
    /// <param name="key">The object key within the configured bucket or container.</param>
    /// <param name="etag">The ETag identifying the object version.</param>
    /// <param name="offset">The first byte to read.</param>
    /// <param name="count">The number of bytes to read.</param>
    /// <param name="token">Cancels the storage operation.</param>
    Task<Stream> OpenAsync(string key, string etag, long offset, long count, CancellationToken token);
    /// <summary>
    /// Create an object-specific HTTPS link for direct read access.
    /// </summary>
    /// <param name="key">The object key within the configured bucket or container.</param>
    /// <param name="method">The authorized HTTP method, GET or HEAD.</param>
    /// <param name="expires">The latest permitted expiry time.</param>
    /// <param name="token">Cancels the storage operation.</param>
    Task<Uri> SignAsync(string key, string method, DateTimeOffset expires, CancellationToken token);
}

/// <summary>
/// Creates storage clients from trusted host configuration.
/// </summary>
public interface IMediaProvider
{
    string Kind { get; }
    /// <summary>
    /// Create a client restricted to a host-owned storage profile.
    /// </summary>
    /// <param name="profile">Host settings for this storage origin.</param>
    /// <param name="configuration">Host configuration used to resolve credential references.</param>
    IMediaOrigin Connect(IConfigurationSection profile, IConfiguration configuration);
}

/// <summary>
/// Reports a public HTTP status without exposing provider messages or credentials.
/// </summary>
public sealed class MediaOriginException(int status) : Exception("Media storage request failed.")
{
    public int Status { get; } = status;
}

/// <summary>
/// Resolves named sources against host-owned storage clients.
/// </summary>
internal sealed class MediaCatalog : IDisposable
{
    private readonly Dictionary<string, IMediaOrigin> _origins = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _roots = new(StringComparer.Ordinal);
    private FrozenDictionary<string, MediaSource> _active;
    private readonly AsyncLocal<FrozenDictionary<string, MediaSource>?> _candidate = new();

    /// <summary>
    /// Load startup sources and initialize the registered storage clients.
    /// </summary>
    /// <param name="configuration">Host configuration containing the media section.</param>
    /// <param name="providers">Storage implementations installed by the host.</param>
    public MediaCatalog(IConfiguration configuration, IEnumerable<IMediaProvider> providers)
    {
        var section = configuration.GetSection("Gateway:Media");
        AllowManagedSources = section.GetValue<bool>("AllowManagedSources");
        HostSources = section.GetSection("Sources").Get<MediaSource[]>() ?? [];
        var factories = providers.ToDictionary(p => p.Kind, StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var profile in section.GetSection("Profiles").GetChildren())
            {
                if (!ValidName(profile.Key) || !factories.TryGetValue(profile["Provider"] ?? "", out var provider))
                {
                    throw new ArgumentException("Unknown media provider or invalid profile name.");
                }
                var root = profile["RootPrefix"] ?? "";
                if (root.Length > 0 && !ValidKey(root))
                {
                    throw new ArgumentException("Invalid media profile root prefix.");
                }
                _roots.Add(profile.Key, root);
                _origins.Add(profile.Key, provider.Connect(profile, configuration));
            }
            _active = Prepare([]);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool AllowManagedSources { get; }
    public IReadOnlyList<MediaSource> HostSources { get; }
    public IEnumerable<string> Profiles => _origins.Keys;
    public IEnumerable<string> Names => Volatile.Read(ref _active).Keys;

    /// <summary>
    /// Require an HTTPS origin without embedded credentials, query parameters, or a path.
    /// </summary>
    /// <param name="value">The configured endpoint.</param>
    public static Uri HttpsEndpoint(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/")
        {
            throw new ArgumentException("Media endpoints require an HTTPS origin.");
        }
        return uri;
    }

    /// <summary>
    /// Check a source or profile identifier.
    /// </summary>
    /// <param name="name">The configured identifier.</param>
    public static bool ValidName(string? name) => name is { Length: > 0 and <= 64 } &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>
    /// Check the key length and reject ambiguous directory segments.
    /// </summary>
    /// <param name="key">The object key within the configured bucket or container.</param>
    public static bool ValidKey(string? key) => key is { Length: > 0 and <= 1024 } && Encoding.UTF8.GetByteCount(key) <= 1024 &&
        !key.Any(c => char.IsControl(c) || c == '\\') && key.Split('/').All(s => s.Length > 0 && s is not ("." or "..")) &&
        !key.Contains("%2f", StringComparison.OrdinalIgnoreCase) && !key.Contains("%5c", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Validate source names and prefixes before saving a draft.
    /// </summary>
    /// <param name="sources">The candidate set of source definitions.</param>
    public static void ValidateDefinitions(IReadOnlyList<MediaSource>? sources)
    {
        if (sources == null || sources.Count > 256 || sources.Any(s => s == null || !ValidName(s.Name) || !ValidName(s.Profile) ||
            s.Prefix == null || s.Prefix.Length != 0 && !ValidKey(s.Prefix)) ||
            sources.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != sources.Count)
        {
            throw new ArgumentException("Invalid or duplicate media source.");
        }
    }

    /// <summary>
    /// Build an immutable catalog and verify all profile references.
    /// </summary>
    /// <param name="managed">Sources supplied by an operator or deployment group.</param>
    public FrozenDictionary<string, MediaSource> Prepare(MediaSource[] managed)
    {
        if (managed.Length > 0 && !AllowManagedSources)
        {
            throw new ArgumentException("Managed media sources are disabled.");
        }
        var all = HostSources.Concat(managed).ToArray();
        ValidateDefinitions(all);
        if (all.Any(s => !_origins.ContainsKey(s.Profile)))
        {
            throw new ArgumentException("Media source requires a registered host profile.");
        }
        return all.ToFrozenDictionary(s => s.Name, StringComparer.Ordinal);
    }

    // Candidate sources are visible only to the asynchronous snapshot compilation that owns them.
    internal bool IsStaging => _candidate.Value != null;

    /// <summary>
    /// Select the source catalog for the current asynchronous compilation.
    /// </summary>
    /// <param name="sources">The candidate catalog, or null to end compilation.</param>
    public void Stage(FrozenDictionary<string, MediaSource>? sources) => _candidate.Value = sources;

    /// <summary>
    /// Publish a prepared catalog for future requests.
    /// </summary>
    /// <param name="sources">The validated source definitions.</param>
    public void Activate(FrozenDictionary<string, MediaSource> sources) => Volatile.Write(ref _active, sources);

    /// <summary>
    /// Look up a source in the currently published catalog.
    /// </summary>
    /// <param name="name">The bound source name.</param>
    internal MediaSource? FindActive(string name) => Volatile.Read(ref _active).GetValueOrDefault(name);

    /// <summary>
    /// Resolve a source when compiling a route.
    /// </summary>
    /// <param name="name">The bound source name.</param>
    internal MediaSource Resolve(string name) => (_candidate.Value ?? Volatile.Read(ref _active)).GetValueOrDefault(name)
        ?? throw new ArgumentException("Unknown media source.");

    /// <summary>
    /// Combine the trusted profile root, source prefix, and validated route key.
    /// </summary>
    /// <param name="source">The source selected by the route.</param>
    /// <param name="key">The object key within the configured bucket or container.</param>
    internal string ObjectKey(MediaSource source, string key) =>
        string.Join('/', new[] { _roots[source.Profile], source.Prefix, key }.Where(s => s.Length > 0));

    /// <summary>
    /// Return the host-owned client for this source.
    /// </summary>
    /// <param name="source">The source selected by the route.</param>
    internal IMediaOrigin Origin(MediaSource source) => _origins[source.Profile];

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var origin in _origins.Values)
        {
            origin.Dispose();
        }
    }
}
