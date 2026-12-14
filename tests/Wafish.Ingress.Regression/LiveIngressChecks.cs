using System.Net;
using System.Net.Sockets;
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

    private static HttpClient CreateFixtureBrowser() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        // Disposable loopback fixtures use self-signed certificates. Never use this client for production.
        SslOptions = new() { RemoteCertificateValidationCallback = (_, _, _, _) => true },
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
