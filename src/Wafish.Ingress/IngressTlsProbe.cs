using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Wafish.Ingress;

/// <summary>
/// Observes a trusted certificate on one TLS listener independently of provider configuration status.
/// </summary>
/// <param name="Host">The requested TLS server name.</param>
/// <param name="Sha256">The observed leaf certificate fingerprint.</param>
/// <param name="ExpiresAt">The certificate expiry in UTC.</param>
public sealed record IngressTlsObservation(string Host, string Sha256, DateTimeOffset ExpiresAt);

/// <summary>
/// Verifies the TLS handshake, certificate hostname, chain and expected leaf fingerprint.
/// </summary>
public static class IngressTlsProbe
{
    /// <summary>
    /// Connects to an explicitly selected listener using the requested DNS hostname as SNI.
    /// </summary>
    /// <param name="address">The trusted listener address, independent of public DNS.</param>
    /// <param name="port">The HTTPS listener port.</param>
    /// <param name="host">The expected exact DNS hostname.</param>
    /// <param name="expectedSha256">The SHA-256 fingerprint of the expected leaf certificate.</param>
    /// <param name="privateRoot">An optional explicitly trusted private CA, rather than system trust.</param>
    /// <param name="cancellationToken">A bounded caller-owned cancellation token.</param>
    public static async Task<IngressTlsObservation> ObserveAsync(IPAddress address, int port, string host,
        string expectedSha256, X509Certificate2? privateRoot = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (port is < 1 or > 65535 || string.IsNullOrEmpty(host) || Uri.CheckHostName(host) != UriHostNameType.Dns ||
            host.EndsWith('.') || !host.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.') ||
            string.IsNullOrEmpty(expectedSha256) || expectedSha256.Length != 64 || !expectedSha256.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("A valid listener, exact DNS hostname and SHA-256 certificate fingerprint are required.");
        }

        var options = new SslClientAuthenticationOptions
        {
            TargetHost = host,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.Online,
            AllowTlsResume = false
        };
        if (privateRoot is not null)
        {
            // Private fixtures and private CAs may not publish revocation endpoints.
            // Chain, validity and hostname checks remain enabled.
            options.CertificateChainPolicy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                CustomTrustStore = { privateRoot },
                ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") },
                RevocationMode = X509RevocationMode.NoCheck
            };
        }

        using var client = new TcpClient(address.AddressFamily);
        await client.ConnectAsync(address, port, cancellationToken);
        using var tls = new SslStream(client.GetStream());
        await tls.AuthenticateAsClientAsync(options, cancellationToken);
        if (tls.RemoteCertificate is not { } remote)
        {
            throw new AuthenticationException("The listener did not supply a certificate.");
        }
        using var leaf = X509CertificateLoader.LoadCertificate(remote.GetRawCertData());
        var fingerprint = leaf.GetCertHashString(HashAlgorithmName.SHA256);
        if (!string.Equals(fingerprint, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthenticationException("The listener did not serve the expected certificate generation.");
        }
        return new IngressTlsObservation(host, fingerprint, new DateTimeOffset(leaf.NotAfter.ToUniversalTime()));
    }
}
