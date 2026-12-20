using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Configuration;
using System.Text.Json;

namespace Wafish.AppHost;

/// <summary>Runs a real Wafish gateway with a separately managed local ingress process.</summary>
internal static class IntegratedIngressResources
{
    internal static async Task AddIntegratedIngressAsync(this IDistributedApplicationBuilder builder, TopologyState topology)
    {
        var provider = (builder.Configuration["IngressProvider"] ?? "").ToLowerInvariant();
        if (provider is not ("caddy" or "traefik"))
        {
            throw new ArgumentException("IngressGateway requires IngressProvider=Caddy or Traefik.");
        }

        var httpsPort = builder.Configuration.GetValue("Ingress:HttpsPort", 17443);
        var adminPort = builder.Configuration.GetValue("Ingress:AdminPort", 17019);
        var gatewayPort = builder.Configuration.GetValue("Ingress:GatewayPort", 17520);
        var proxyPort = builder.Configuration.GetValue("Ingress:ProxyPort", 17521);
        var grpcPort = builder.Configuration.GetValue("Ingress:GrpcPort", 17522);
        int[] ports = [httpsPort, adminPort, gatewayPort, proxyPort, grpcPort];
        if (ports.Any(port => port is < 1024 or > 65535) || ports.Distinct().Count() != ports.Length)
        {
            throw new ArgumentException("IngressGateway requires five distinct non-privileged ports.");
        }

        var hybrid = builder.Configuration.GetValue<bool>("Ingress:EnableDirectFixture");
        var directory = Path.Combine(topology.DataDirectory, "ingress-gateway-" + provider + (hybrid ? "-hybrid" : ""));
        var dynamicDirectory = Path.Combine(directory, "dynamic");
        var stateDirectory = Path.Combine(directory, "state");
        Directory.CreateDirectory(dynamicDirectory);
        Directory.CreateDirectory(stateDirectory);
        // Start this dedicated development fixture without stale routes. The topology lease is held.
        // Never restore a direct route before the current gateway ownership guard is initialized.
        File.Delete(Path.Combine(dynamicDirectory, "wafish-managed.yaml"));

        var localTool = Path.Combine(builder.AppHostDirectory, ".data", "ingress-tools", provider);
        var executable = builder.Configuration["Ingress:Executable"] ?? (File.Exists(localTool) ? localTool : provider);

        IResourceBuilder<ExecutableResource> ingress;
        if (provider == "caddy")
        {
            var bootstrap = Path.Combine(directory, "bootstrap.json");
            await File.WriteAllTextAsync(bootstrap, JsonSerializer.Serialize(new
            {
                admin = new { listen = $"127.0.0.1:{adminPort}" }
            }));
            ingress = builder.AddExecutable("native-caddy", executable, directory, "run", "--config", bootstrap)
                .WithEnvironment("XDG_CONFIG_HOME", Path.Combine(directory, "config"))
                .WithEnvironment("XDG_DATA_HOME", Path.Combine(directory, "data"));
        }
        else
        {
            ingress = builder.AddExecutable("native-traefik", executable, directory,
                "--api.insecure=true", $"--entrypoints.traefik.address=127.0.0.1:{adminPort}",
                $"--entrypoints.websecure.address=127.0.0.1:{httpsPort}",
                $"--providers.file.directory={dynamicDirectory}", "--providers.file.watch=true");
        }
        ingress.WithHttpEndpoint(port: adminPort, targetPort: adminPort, name: "admin", isProxied: false)
            .WithHttpHealthCheck(provider == "caddy" ? "/config/" : "/api/version", endpointName: "admin");

        var secret = builder.AddParameter(topology.Parameter("ingress-" + provider + "-api-key"),
            new GenerateParameterDefault { MinLength = 32 }, secret: true, persist: true);
        var backend = builder.AddProject<Projects.SampleLocalService>("ingress-service", project =>
            {
                project.ExcludeLaunchProfile = true;
                project.ExcludeKestrelEndpoints = true;
            })
            .WithHttpEndpoint(name: "http", env: "BACKEND_HTTP_PORT", isProxied: false)
            .WithEnvironment("Sample__Orchestrated", "true")
            .WithEnvironment("Gateway__Registration__Enabled", "false")
            .WithEnvironment("Gateway__Registration__InstanceId", "ingress-service")
            .WithHttpHealthCheck("/health");

        var gateway = builder.AddProject<Projects.SampleGateway>("ingress-gateway", project =>
            {
                project.ExcludeLaunchProfile = true;
                project.ExcludeKestrelEndpoints = true;
            })
            .WithHttpEndpoint(port: gatewayPort, name: "http", env: "GATEWAY_HTTP_PORT", isProxied: false)
            .WithHttpEndpoint(port: grpcPort, name: "grpc", env: "GATEWAY_GRPC_PORT", isProxied: false)
            .WithHttpEndpoint(port: proxyPort, name: "proxy", env: "GATEWAY_PROXY_PORT", isProxied: false)
            .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
            .WithEnvironment("ASPNETCORE_AUTO_BROWSER", "0")
            .WithEnvironment("Sample__Orchestrated", "true")
            .WithEnvironment("Gateway__Registration__Enabled", "false")
            .WithEnvironment("Gateway__Deployment__Mode", "Split")
            .WithEnvironment("Gateway__Deployment__EndpointRoles__Gateway", "Dashboard")
            .WithEnvironment("Gateway__Deployment__EndpointRoles__Grpc", "Proxy")
            .WithEnvironment("Gateway__Deployment__EndpointRoles__NativeProxy", "Proxy")
            .WithEnvironment("Gateway__Dashboard__Auth__AuthMode", "ApiKey")
            .WithEnvironment("Gateway__Dashboard__Auth__ApiKey", secret)
            .WithEnvironment("Gateway__Dashboard__Auth__TwoFactorStatePath", Path.Combine(directory, "twofactor.json"))
            .WithEnvironment("Gateway__Storage__Sqlite__ConnectionString", $"Data Source={Path.Combine(directory, "gateway.db")}")
            .WithEnvironment("Sample__NativeIngress__Provider", provider)
            .WithEnvironment("Sample__NativeIngress__DedicatedInstance", "true")
            .WithEnvironment("Sample__NativeIngress__AutomaticReconciliation",
                builder.Configuration.GetValue<bool>("Ingress:AutomaticReconciliation") ? "true" : "false")
            .WithEnvironment("Sample__NativeIngress__AdminUrl", "http://127.0.0.1:" + adminPort.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/")
            .WithEnvironment("Sample__NativeIngress__ProxyOrigin", "http://127.0.0.1:" + proxyPort.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/")
            .WithEnvironment("Sample__NativeIngress__HttpsPort", httpsPort.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .WithEnvironment("Sample__NativeIngress__ApprovedHosts__0", "native.dev.localhost")
            .WithEnvironment("Sample__NativeIngress__StateDirectory", stateDirectory)
            .WithEnvironment("Sample__NativeIngress__Scope", topology.Id + "-" + provider)
            .WithEnvironment("Sample__NativeIngress__DynamicDirectory", dynamicDirectory)
            .WithEnvironment("ReverseProxy__Routes__native-fixture__ClusterId", "native-fixture")
            .WithEnvironment("ReverseProxy__Routes__native-fixture__Match__Hosts__0", "native.dev.localhost")
            .WithEnvironment("ReverseProxy__Routes__native-fixture__Match__Path", "/api/local-service/instance")
            .WithEnvironment("ReverseProxy__Clusters__native-fixture__Destinations__one__Address", backend.GetEndpoint("http"))
            .WaitFor(backend).WaitFor(ingress);
        if (hybrid)
        {
            var direct = builder.AddProject<Projects.SampleLocalService>("ingress-direct-service", project =>
                {
                    project.ExcludeLaunchProfile = true;
                    project.ExcludeKestrelEndpoints = true;
                })
                .WithHttpEndpoint(name: "http", env: "BACKEND_HTTP_PORT", isProxied: false)
                .WithEnvironment("Sample__Orchestrated", "true")
                .WithEnvironment("Sample__NativeDirectFixture", "true")
                .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
                .WithEnvironment("Gateway__Registration__Enabled", "false")
                .WithEnvironment("Gateway__Registration__InstanceId", "ingress-direct-service")
                .WithHttpHealthCheck("/health");
            gateway.WithEnvironment("Sample__NativeIngress__EnableDirectFixture", "true")
                .WithEnvironment("Sample__NativeIngress__ManageApplications",
                    builder.Configuration.GetValue<bool>("Ingress:ManageApplications") ? "true" : "false")
                .WithEnvironment("Sample__NativeIngress__DirectFixturePort", direct.GetEndpoint("http").Property(EndpointProperty.Port))
                .WaitFor(direct);
        }

        gateway.WithUrlForEndpoint("http", url =>
        {
            url.Url = "/console";
            url.DisplayText = "Wafish administration";
        });
    }
}
