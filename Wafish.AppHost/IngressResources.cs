using Wafish.Ingress;

namespace Wafish.AppHost;

/// <summary>Runs both native compilers against isolated disposable HTTP fixtures.</summary>
internal static class IngressResources
{
    internal static async Task AddIngressSmokeAsync(this IDistributedApplicationBuilder builder, TopologyState topology)
    {
        var directory = Path.Combine(topology.DataDirectory, "ingress-smoke");
        var caddyDirectory = Path.Combine(directory, "caddy");
        var traefikDirectory = Path.Combine(directory, "traefik");
        Directory.CreateDirectory(caddyDirectory);
        Directory.CreateDirectory(traefikDirectory);

        var first = builder.AddContainer("ingress-backend-one", "docker.io/traefik/whoami", "v1.11.0");
        var second = builder.AddContainer("ingress-backend-two", "docker.io/traefik/whoami", "v1.11.0");

        // Aspire resolves container resource names within the shared container network.
        var configuration = new IngressConfiguration(1,
        [
            new IngressRoute("demo", "native.dev.localhost",
                [new Uri("http://ingress-backend-one:80"), new Uri("http://ingress-backend-two:80")]),
            new IngressRoute("other", "other.dev.localhost", [new Uri("http://ingress-backend-one:80")])
        ]);

        var caddyConfig = new CaddyIngressCompiler(internalTls: true).Compile(configuration);
        await File.WriteAllTextAsync(Path.Combine(caddyDirectory, "ingress.json"), caddyConfig.ToJsonString());
        var traefikConfig = new TraefikIngressCompiler().Compile(configuration);
        await new TraefikConfigurationWriter(traefikDirectory).WriteAsync(traefikConfig);

        builder.AddContainer("native-caddy", "docker.io/library/caddy", "2.10.2")
            .WithEntrypoint("caddy")
            .WithArgs("run", "--config", "/etc/wafish/ingress.json")
            .WithBindMount(caddyDirectory, "/etc/wafish", isReadOnly: true)
            .WithHttpsEndpoint(targetPort: 443, name: "https")
            .WaitFor(first).WaitFor(second);

        builder.AddContainer("native-traefik", "docker.io/library/traefik", "v3.5.4")
            .WithArgs("--entrypoints.websecure.address=:443",
                "--providers.file.directory=/etc/wafish", "--providers.file.watch=true")
            .WithBindMount(traefikDirectory, "/etc/wafish", isReadOnly: true)
            .WithHttpsEndpoint(targetPort: 443, name: "https")
            .WaitFor(first).WaitFor(second);
    }
}
