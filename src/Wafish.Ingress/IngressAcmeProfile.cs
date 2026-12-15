using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;

namespace Wafish.Ingress;

/// <summary>
/// Host-owned ACME settings for a dedicated native ingress provider, using TLS-ALPN-01 only.
/// </summary>
public sealed class IngressAcmeProfile
{
    private readonly HashSet<string> _allowedHosts;

    /// <summary>
    /// Validates and copies the host-approved issuance scope. Private keys remain with the provider.
    /// </summary>
    /// <param name="directory">The explicitly trusted HTTPS ACME directory URL.</param>
    /// <param name="email">The ACME account contact address.</param>
    /// <param name="allowedHosts">Exact DNS names approved for issuance by the host.</param>
    /// <param name="storageDirectory">The private, persistent provider-local storage directory.</param>
    /// <param name="caRootPath">Optional provider-local PEM root for a private ACME endpoint.</param>
    public IngressAcmeProfile(Uri directory, string email, IEnumerable<string> allowedHosts,
        string storageDirectory, string? caRootPath = null)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(allowedHosts);
        if (!directory.IsAbsoluteUri || directory.Scheme != Uri.UriSchemeHttps ||
            directory.Host.Length == 0 || directory.UserInfo.Length != 0 ||
            directory.Query.Length != 0 || directory.Fragment.Length != 0 ||
            directory.AbsolutePath.Length < 2)
        {
            throw new ArgumentException("ACME requires an explicit HTTPS directory URL without credentials, query or fragment.", nameof(directory));
        }

        if (string.IsNullOrEmpty(email) || email.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '@' and not '.' and not '-' and not '_' and not '+') ||
            !MailAddress.TryCreate(email, out var address) || address.Address != email)
        {
            throw new ArgumentException("ACME requires a simple account contact email address.", nameof(email));
        }

        if (!IsProviderPath(storageDirectory) || caRootPath is not null &&
            (!IsProviderPath(caRootPath) || !caRootPath.EndsWith(".pem", StringComparison.Ordinal)))
        {
            throw new ArgumentException("ACME requires absolute provider-local storage and optional PEM trust root paths.");
        }

        _allowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var host in allowedHosts)
        {
            if (string.IsNullOrEmpty(host) || !host.Contains('.') || host.EndsWith('.') ||
                Uri.CheckHostName(host) != UriHostNameType.Dns ||
                !host.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.') ||
                host.Split('.').Any(label => label.Length is < 1 or > 63 || label.StartsWith('-') || label.EndsWith('-')) ||
                host.Length > 253 || !_allowedHosts.Add(host))
            {
                throw new ArgumentException("ACME issuance requires unique exact fully qualified DNS names.", nameof(allowedHosts));
            }
        }
        if (_allowedHosts.Count == 0)
        {
            throw new ArgumentException("ACME requires an explicit nonempty hostname allowlist.", nameof(allowedHosts));
        }

        Directory = directory;
        Email = email;
        StorageDirectory = storageDirectory;
        CaRootPath = caRootPath;
        // A changed startup profile must not accidentally reference the previous Traefik resolver.
        var identity = string.Join('\n', directory.AbsoluteUri, email, storageDirectory, caRootPath ?? "");
        ResolverName = "wafish-acme-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
    }

    /// <summary>The deterministic identity of the static resolver settings.</summary>
    internal string ResolverName { get; }

    /// <summary>The ACME directory selected by the trusted host.</summary>
    public Uri Directory { get; }

    /// <summary>The ACME account contact address.</summary>
    public string Email { get; }

    /// <summary>The dedicated persistent directory in the native provider's namespace.</summary>
    public string StorageDirectory { get; }

    /// <summary>Optional CA trust root for the ACME endpoint, not for the issued site certificate.</summary>
    public string? CaRootPath { get; }

    /// <summary>
    /// Requires every active hostname to be explicitly approved and rejects mixed certificate modes.
    /// </summary>
    /// <param name="configuration">The validated desired ingress routes.</param>
    internal void Validate(IngressConfiguration configuration)
    {
        if (configuration.FileCertificates is not null || configuration.Routes.Any(route => !_allowedHosts.Contains(route.Host)))
        {
            throw new ArgumentException("ACME cannot be combined with PEM certificates and may only issue for host-approved exact names.");
        }
    }

    /// <summary>
    /// Checks the provider path syntax without opening private storage from Wafish.
    /// </summary>
    /// <param name="path">An absolute POSIX path in the provider namespace.</param>
    private static bool IsProviderPath(string path) =>
        !string.IsNullOrEmpty(path) && path.StartsWith('/') &&
        path.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.') &&
        path[1..].Split('/').All(segment => segment.Length > 0 && segment is not "." and not "..");
}
