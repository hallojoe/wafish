using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Wafish.Ingress;

/// <summary>Exercises dedicated disposable proxies supplied by the local smoke script.</summary>
internal static class LiveIngressChecks
{
    internal static async Task RunAsync()
    {
        using var caddyAdmin = Client("WAFISH_TEST_CADDY_ADMIN");
        using var traefikAdmin = Client("WAFISH_TEST_TRAEFIK_ADMIN");
        var directory = Environment.GetEnvironmentVariable("WAFISH_TEST_TRAEFIK_DIRECTORY")
            ?? throw new InvalidOperationException("Set WAFISH_TEST_TRAEFIK_DIRECTORY.");
        var caddy = new IngressDeploymentCoordinator(
            new CaddyIngressCompiler("0.0.0.0:2019", internalTls: true),
            new CaddyDeploymentTarget(caddyAdmin), TimeSpan.FromSeconds(30));
        var traefik = new IngressDeploymentCoordinator(
            new TraefikIngressCompiler(),
            new TraefikDeploymentTarget(new TraefikConfigurationWriter(directory), traefikAdmin), TimeSpan.FromSeconds(30));

        var first = new Uri("http://ingress-backend-one:80");
        var second = new Uri("http://ingress-backend-two:80");
        var website = new IngressRoute("website", "native.dev.localhost", [first, second]);
        var other = new IngressRoute("other", "other.dev.localhost", [first]);

        foreach (var fixture in new[]
        {
            (Name: "Caddy", Coordinator: caddy, Port: Port("WAFISH_TEST_CADDY_HTTPS")),
            (Name: "Traefik", Coordinator: traefik, Port: Port("WAFISH_TEST_TRAEFIK_HTTPS"))
        })
        {
            using var browser = CreateFixtureBrowser();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var ct = timeout.Token;

            await DeployAsync(fixture.Coordinator, new IngressConfiguration(1, [website, other]), ct);

            var identities = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < 8; index++)
            {
                identities.Add(await ReadIdentityAsync(browser, website.Host, fixture.Port, ct));
            }
            Require(identities.SetEquals(["backend-one", "backend-two"]), $"{fixture.Name}: both destinations served requests");
            Require(await ReadIdentityAsync(browser, other.Host, fixture.Port, ct) == "backend-one", $"{fixture.Name}: hostname isolation");

            await DeployAsync(fixture.Coordinator, new IngressConfiguration(2, [website with { Destinations = [second] }, other]), ct);
            for (var index = 0; index < 4; index++)
            {
                Require(await ReadIdentityAsync(browser, website.Host, fixture.Port, ct) == "backend-two", $"{fixture.Name}: removed destination no longer receives new requests");
            }

            await DeployAsync(fixture.Coordinator, new IngressConfiguration(3, [website with { Destinations = [second] }]), ct);
            Require(await ReadIdentityAsync(browser, website.Host, fixture.Port, ct) == "backend-two", $"{fixture.Name}: remaining route works after deletion");
            await RequireRemovedAsync(browser, other.Host, fixture.Port, ct);
            // A destination with a closed port must be removed from rotation by active health checks.
            var unhealthy = new Uri("http://ingress-backend-one:1");
            var checkedRoute = website with
            {
                Destinations = [unhealthy, second],
                HealthCheck = new IngressHealthCheck("/", 2, 1)
            };
            await DeployAsync(fixture.Coordinator, new IngressConfiguration(4, [checkedRoute]), ct);
            await Task.Delay(TimeSpan.FromSeconds(6), ct);
            for (var index = 0; index < 8; index++)
            {
                // No retry: a request sent to an unhealthy backend fails this check.
                using var response = await browser.GetAsync($"https://{website.Host}:{fixture.Port}/", ct);
                response.EnsureSuccessStatusCode();
                Require((await response.Content.ReadAsStringAsync(ct)).Contains("Hostname: backend-two", StringComparison.Ordinal),
                    $"{fixture.Name}: active health check excluded unavailable backend");
            }
            Console.WriteLine($"{fixture.Name}: live hostname, load balancing, update, deletion and active health checks passed.");
        }

        // Separate coordinators use explicit PEM references instead of the legacy fixture TLS modes.
        var certificateCaddy = new IngressDeploymentCoordinator(
            new CaddyIngressCompiler("0.0.0.0:2019"),
            new CaddyDeploymentTarget(caddyAdmin), TimeSpan.FromSeconds(30));
        var certificateTraefik = new IngressDeploymentCoordinator(
            new TraefikIngressCompiler(),
            new TraefikDeploymentTarget(new TraefikConfigurationWriter(directory), traefikAdmin), TimeSpan.FromSeconds(30));
        await CheckCertificatesAsync(certificateCaddy, Port("WAFISH_TEST_CADDY_HTTPS"), first);
        await CheckCertificatesAsync(certificateTraefik, Port("WAFISH_TEST_TRAEFIK_HTTPS"), first);
    }

    /// <summary>
    /// Verifies trusted initial issuance and replacement using new provider-local file references.
    /// </summary>
    /// <param name="coordinator">The dedicated fixture deployment coordinator.</param>
    /// <param name="port">The published HTTPS listener port.</param>
    /// <param name="destination">The disposable backend origin.</param>
    private static async Task CheckCertificatesAsync(IngressDeploymentCoordinator coordinator, int port, Uri destination)
    {
        var directory = Environment.GetEnvironmentVariable("WAFISH_TEST_CERTIFICATE_DIRECTORY")
            ?? throw new InvalidOperationException("Set WAFISH_TEST_CERTIFICATE_DIRECTORY.");
        var rootPath = Environment.GetEnvironmentVariable("WAFISH_TEST_CERTIFICATE_ROOT")
            ?? throw new InvalidOperationException("Set WAFISH_TEST_CERTIFICATE_ROOT.");
        using var root = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(rootPath));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = timeout.Token;
        var route = new IngressRoute("certificate", "cert.dev.localhost", [destination]);
        string? previousFingerprint = null;
        for (var generation = 1; generation <= 2; generation++)
        {
            using var expected = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(Path.Combine(directory, $"cert-{generation}.pem"), ct));
            var fingerprint = expected.GetCertHashString(HashAlgorithmName.SHA256);
            await DeployAsync(coordinator, new IngressConfiguration(generation, [route])
            {
                FileCertificates = [new IngressFileCertificate(route.Host,
                    $"/etc/wafish/certificates/cert-{generation}.pem", $"/etc/wafish/certificates/key-{generation}.pem")]
            }, ct);

            // Routing observation cannot establish that the provider loaded the new leaf certificate.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var observation = await IngressTlsProbe.ObserveAsync(IPAddress.Loopback, port, route.Host, fingerprint, root, ct);
                    Require(observation.ExpiresAt > DateTimeOffset.UtcNow, "Observed certificate is valid");
                    break;
                }
                catch (Exception ex) when (attempt < 60 && (ex is AuthenticationException or IOException or SocketException))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
                }
            }

            // Even a valid chain and hostname must not satisfy a different expected leaf fingerprint.
            var wrongFingerprint = previousFingerprint ?? new string('0', 64);
            try
            {
                await IngressTlsProbe.ObserveAsync(IPAddress.Loopback, port, route.Host, wrongFingerprint, root, ct);
                throw new InvalidOperationException("Incorrect certificate fingerprint was accepted.");
            }
            catch (AuthenticationException)
            {
            }
            previousFingerprint = fingerprint;
        }

        // The private fixture CA is intentionally not installed into system trust.
        try
        {
            await IngressTlsProbe.ObserveAsync(IPAddress.Loopback, port, route.Host, previousFingerprint!, cancellationToken: ct);
            throw new InvalidOperationException("Untrusted fixture certificate was accepted.");
        }
        catch (AuthenticationException)
        {
        }
        try
        {
            await IngressTlsProbe.ObserveAsync(IPAddress.Loopback, port, "unknown.dev.localhost", previousFingerprint!, root, ct);
            throw new InvalidOperationException("Certificate accepted for the wrong hostname.");
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException)
        {
        }

        // Verify HTTPS traffic using the same private trust chain, without disabling certificate validation.
        using var trustedBrowser = CreateFixtureBrowser(root);
        Require(await ReadIdentityAsync(trustedBrowser, route.Host, port, ct) == "backend-one",
            $"{coordinator.Provider}: trusted HTTPS reaches the intended backend");
        Console.WriteLine($"{coordinator.Provider}: trusted certificate handshake, rotation, fingerprint, chain and hostname checks passed.");
    }

    private const string CaddyAcmeHost = "caddy.wafish-acme.test";
    private const string TraefikAcmeHost = "traefik.wafish-acme.test";

    /// <summary>
    /// Creates the exact host-owned ACME profile used by the local fixture.
    /// </summary>
    /// <param name="host">The dedicated Docker DNS alias.</param>
    private static IngressAcmeProfile FixtureAcmeProfile(string host) =>
        new(new Uri("https://pebble.wafish-acme.test:14000/dir"), "fixture@example.test",
            [host], "/etc/wafish/acme-state", "/etc/wafish/acme-ca/endpoint-ca.pem");

    /// <summary>
    /// Writes Traefik's startup configuration before the isolated provider is launched.
    /// </summary>
    /// <param name="path">The fixture-owned configuration file.</param>
    internal static async Task WriteAcmeTraefikStartupAsync(string path)
    {
        var compiler = new TraefikIngressCompiler(acmeProfile: FixtureAcmeProfile(TraefikAcmeHost));
        var config = compiler.CompileAcmeStartupConfiguration();
        config["api"] = new JsonObject { ["insecure"] = true };
        config["providers"] = new JsonObject
        {
            ["file"] = new JsonObject { ["directory"] = "/etc/wafish/dynamic", ["watch"] = true }
        };
        await File.WriteAllTextAsync(path, config.ToJsonString());
    }

    /// <summary>
    /// Exercises actual TLS-ALPN-01 issuance by each native provider against the private ACME fixture,
    /// or verifies that persistent certificate storage retained the same issued leaf after restart.
    /// </summary>
    /// <param name="restarted">Whether the fixtures have been restarted after initial issuance.</param>
    internal static async Task RunAcmeAsync(bool restarted)
    {
        using var caddyAdmin = Client("WAFISH_TEST_CADDY_ADMIN");
        using var traefikAdmin = Client("WAFISH_TEST_TRAEFIK_ADMIN");
        var directory = Environment.GetEnvironmentVariable("WAFISH_TEST_TRAEFIK_DIRECTORY")
            ?? throw new InvalidOperationException("Set WAFISH_TEST_TRAEFIK_DIRECTORY.");
        var rootPath = Environment.GetEnvironmentVariable("WAFISH_TEST_ACME_ISSUING_ROOT")
            ?? throw new InvalidOperationException("Set WAFISH_TEST_ACME_ISSUING_ROOT.");
        var evidencePath = Environment.GetEnvironmentVariable("WAFISH_TEST_ACME_EVIDENCE")
            ?? throw new InvalidOperationException("Set WAFISH_TEST_ACME_EVIDENCE.");
        using var root = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(rootPath));
        var prior = restarted ? JsonNode.Parse(await File.ReadAllTextAsync(evidencePath))!.AsObject() : new JsonObject();
        var evidence = new JsonObject();
        var caddy = new IngressDeploymentCoordinator(
            new CaddyIngressCompiler("0.0.0.0:2019", acmeProfile: FixtureAcmeProfile(CaddyAcmeHost)),
            new CaddyDeploymentTarget(caddyAdmin), TimeSpan.FromSeconds(30));
        var traefik = new IngressDeploymentCoordinator(
            new TraefikIngressCompiler(acmeProfile: FixtureAcmeProfile(TraefikAcmeHost)),
            new TraefikDeploymentTarget(new TraefikConfigurationWriter(directory), traefikAdmin), TimeSpan.FromSeconds(30));

        foreach (var fixture in new[]
        {
            (Name: "Caddy", Coordinator: caddy, Host: CaddyAcmeHost, Port: Port("WAFISH_TEST_CADDY_HTTPS")),
            (Name: "Traefik", Coordinator: traefik, Host: TraefikAcmeHost, Port: Port("WAFISH_TEST_TRAEFIK_HTTPS"))
        })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var ct = timeout.Token;
            var route = new IngressRoute("acme", fixture.Host, [new Uri("http://ingress-backend-one:80")]);
            await DeployAsync(fixture.Coordinator, new IngressConfiguration(1, [route]), ct);

            IngressTlsObservation observation;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    observation = await IngressTlsProbe.ObserveIssuedAsync(IPAddress.Loopback, fixture.Port, fixture.Host, root, ct);
                    break;
                }
                catch (Exception ex) when (attempt < 180 && (ex is AuthenticationException or IOException or SocketException))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
                }
            }

            Require(observation.ExpiresAt > DateTimeOffset.UtcNow.AddDays(1), $"{fixture.Name}: issued leaf has a valid expiry");
            if (restarted)
            {
                Require(prior[fixture.Name]?.GetValue<string>() == observation.Sha256, $"{fixture.Name}: persisted leaf reused after restart");
            }
            evidence[fixture.Name] = observation.Sha256;
            using var trustedBrowser = CreateFixtureBrowser(root);
            Require(await ReadIdentityAsync(trustedBrowser, fixture.Host, fixture.Port, ct) == "backend-one",
                $"{fixture.Name}: trusted ACME HTTPS reaches the intended backend");
            Console.WriteLine(restarted
                ? $"{fixture.Name}: ACME certificate storage survives provider restart."
                : $"{fixture.Name}: real TLS-ALPN-01 ACME issuance, trusted HTTPS and expiry observation passed.");
        }
        if (!restarted)
        {
            await File.WriteAllTextAsync(evidencePath, evidence.ToJsonString());
        }
    }

    private static async Task DeployAsync(IngressDeploymentCoordinator coordinator, IngressConfiguration configuration, CancellationToken ct)
    {
        var status = await coordinator.DeployAsync(configuration, ct);
        Require(status.Phase == IngressDeploymentPhase.Observed && status.LastObservedRevision == configuration.Revision,
            $"Provider did not observe revision {configuration.Revision}: {status.Phase}");
    }

    private static async Task<string> ReadIdentityAsync(HttpClient browser, string host, int port, CancellationToken ct)
    {
        // Caddy may need a moment to finish issuing its disposable internal certificate.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var response = await browser.GetAsync($"https://{host}:{port}/", ct);
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadAsStringAsync(ct);
                var identity = body.Split('\n').Select(line => line.Trim())
                    .FirstOrDefault(line => line.StartsWith("Hostname: ", StringComparison.Ordinal));
                if (identity is not null)
                {
                    return identity["Hostname: ".Length..];
                }
                throw new InvalidOperationException("Unexpected whoami fixture response.");
            }
            catch (HttpRequestException) when (attempt < 20)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
            }
        }
    }

    private static async Task RequireRemovedAsync(HttpClient browser, string host, int port, CancellationToken ct)
    {
        try
        {
            using var response = await browser.GetAsync($"https://{host}:{port}/", ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            Require(!body.Contains("Hostname: backend-", StringComparison.Ordinal), "Deleted hostname still forwarded to a fixture.");
        }
        catch (HttpRequestException)
        {
            // The deleted host can also fail TLS negotiation; that does not reach a backend.
        }
    }

    private static HttpClient Client(string name)
    {
        var address = new Uri(Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"Set {name}."));
        if (address.Scheme != Uri.UriSchemeHttp || address.Host != "127.0.0.1")
        {
            throw new InvalidOperationException($"{name} must point to a dedicated loopback HTTP fixture.");
        }
        return new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = address,
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    private static HttpClient CreateFixtureBrowser(X509Certificate2? privateRoot = null) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        // Only the original disposable self-signed routing fixtures bypass certificate verification.
        SslOptions = privateRoot is null
            ? new() { RemoteCertificateValidationCallback = (_, _, _, _) => true }
            : new()
            {
                CertificateChainPolicy = new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust,
                    CustomTrustStore = { privateRoot },
                    ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") },
                    RevocationMode = X509RevocationMode.NoCheck
                }
            },
        ConnectCallback = async (context, ct) =>
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }) { Timeout = TimeSpan.FromSeconds(10) };

    private static int Port(string name) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var port) && port is > 0 and <= 65535
            ? port : throw new InvalidOperationException($"Set {name} to the published loopback fixture port.");

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
