using Microsoft.Extensions.Configuration;
using Aspire.Hosting.ApplicationModel;
using Wafish.AppHost;

var builder = DistributedApplication.CreateBuilder(args);
var telemetryDiagnostics = builder.Configuration.GetValue<bool>("EnableTelemetryDiagnostics") ? "true" : "false";
var topology = TopologyState.Read(builder.Configuration, builder.AppHostDirectory);
using var topologyLease = topology.Acquire();
var legacyOptions = new[] { "EnableSonarQube", "EnableExternalLogin", "EnableGitHubLogin", "EnableGoogleLogin",
    "EnableRedis", "EnableSecondGateway", "EnableNetworkFaults", "EnableServiceDiscovery", "EnableTelemetryDiagnostics", "UseLegacyTopologyState" };
var profile = builder.Configuration["SampleProfile"] ?? (legacyOptions.Any(key => builder.Configuration.GetValue<bool>(key)) ? "Gateway" : "Meetup");
if (profile.Equals("Meetup", StringComparison.OrdinalIgnoreCase))
{
    builder.AddMeetup(topology);
    await builder.Build().RunAsync();
    return;
}

if (profile.Equals("IngressSmoke", StringComparison.OrdinalIgnoreCase))
{
    await builder.AddIngressSmokeAsync(topology);
    await builder.Build().RunAsync();
    return;
}

if (profile.Equals("IngressGateway", StringComparison.OrdinalIgnoreCase))
{
    await builder.AddIntegratedIngressAsync(topology);
    await builder.Build().RunAsync();
    return;
}

if (!profile.Equals("Gateway", StringComparison.OrdinalIgnoreCase))
{
    throw new ArgumentException("SampleProfile must be Meetup, Gateway, IngressSmoke, or IngressGateway.");
}

if (builder.Configuration.GetValue<bool>("EnableSonarQube"))
{
    builder.AddSonarQube(topology);
}

var password = builder.AddParameter(topology.Parameter("control-plane-password"),
    new GenerateParameterDefault { MinLength = 32 }, secret: true, persist: true);
var dataDirectory = topology.DataDirectory;

// Direct loopback HTTP avoids HTTP/1 and h2c negotiation on one listener.
// Production administration still requires HTTPS outside direct loopback access.
IResourceBuilder<ProjectResource> AddGateway(string name, bool registration) => builder.AddProject<Projects.SampleGateway>(name, project =>
    {
        project.ExcludeLaunchProfile = true;
        project.ExcludeKestrelEndpoints = true;
    })
    .WithHttpEndpoint(name: "http", env: "GATEWAY_HTTP_PORT", isProxied: false)
    .WithHttpEndpoint(name: "grpc", env: "GATEWAY_GRPC_PORT", isProxied: false)
    .WithEndpoint("grpc", endpoint =>
{
    endpoint.Transport = "http2";
    endpoint.ExcludeReferenceEndpoint = true;
})
    .WithUrlForEndpoint("http", url =>
{
    url.Url = "/console";
    url.DisplayText = "Gateway console";
})
    .WithUrlForEndpoint("grpc", url =>
    {
        url.DisplayText = "gRPC (HTTP/2 clients only)";
        url.DisplayLocation = UrlDisplayLocation.DetailsOnly;
    })
    .WithEnvironment("Sample__Orchestrated", "true")
    .WithEnvironment("Sample__TelemetryDiagnostics", telemetryDiagnostics)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("ASPNETCORE_AUTO_BROWSER", "0")
    .WithEnvironment("Gateway__Registration__Enabled", registration ? "true" : "false")
    .WithEnvironment("Gateway__Security__ControlPlane__AuthMode", "BasicAuth")
    .WithEnvironment("Gateway__Security__ControlPlane__Username", "admin")
    .WithEnvironment("Gateway__Security__ControlPlane__Password", password)
    .WithEnvironment("Gateway__Dashboard__Auth__TwoFactorStatePath", Path.Combine(dataDirectory, name + "-twofactor.json"))
    .WithEnvironment("Gateway__Storage__Sqlite__ConnectionString", $"Data Source={Path.Combine(dataDirectory, name + ".db")}")
    .WithHttpHealthCheck("/ready", endpointName: "http");

var githubLogin = builder.Configuration.GetValue<bool>("EnableGitHubLogin");
var googleLogin = builder.Configuration.GetValue<bool>("EnableGoogleLogin");
if (githubLogin || googleLogin)
{
    if (builder.Configuration.GetValue<bool>("EnableExternalLogin"))
    {
        throw new InvalidOperationException("Select direct GitHub/Google login or EnableExternalLogin.");
    }

    builder.AddDirectLogin(topology, githubLogin, googleLogin);
}
else if (builder.Configuration.GetValue<bool>("EnableExternalLogin"))
{
    builder.AddExternalLogin(topology);
}

if (builder.Configuration.GetValue<bool>("EnableNetworkFaults"))
{
    // The controlled transport fixture uses loopback HTTP and needs no container runtime.
    var faults = builder.AddProject<Projects.Backend>("fault-backend", project =>
        {
            project.ExcludeLaunchProfile = true;
            project.ExcludeKestrelEndpoints = true;
        })
        .WithHttpEndpoint(name: "http", isProxied: false)
        .WithUrlForEndpoint("http", url =>
{
    url.Url = "/benchmark/manifest";
    url.DisplayText = "Fault fixture";
})
        .WithHttpHealthCheck("/health");
    faults.WithArgs(context =>
    {
        context.Args.Add("--transport-faults=true");
        context.Args.Add(ReferenceExpression.Create($"--listen-url={faults.GetEndpoint("http")}"));
    });
}

var gateway = AddGateway("gateway", true);
var console = builder.AddProject<Projects.Wafish_Console>("console", project =>
{
    project.ExcludeLaunchProfile = true;
    project.ExcludeKestrelEndpoints = true;
})
    .WithHttpEndpoint(name: "http", isProxied: false)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("Console__Targets__gateway__Address", ReferenceExpression.Create($"{gateway.GetEndpoint("http")}/wafish"))
    .WaitFor(gateway);
console.WithEnvironment("Console__Targets__gateway__Origin", console.GetEndpoint("http"));
var backends = new List<IResourceBuilder<ProjectResource>>();

foreach (var instance in new[] { "backend-one", "backend-two" })
{
    var backend = builder.AddProject<Projects.SampleLocalService>(instance, project =>
        {
            project.ExcludeLaunchProfile = true;
            project.ExcludeKestrelEndpoints = true;
        })
        .WithHttpEndpoint(name: "http", env: "BACKEND_HTTP_PORT", isProxied: false)
        .WithUrlForEndpoint("http", url =>
{
    url.Url = "/api/local-service/instance";
    url.DisplayText = "Backend instance";
})
        .WithEnvironment("Sample__Orchestrated", "true")
        .WithEnvironment("Sample__TelemetryDiagnostics", telemetryDiagnostics)
        .WithEnvironment("Gateway__Registration__Enabled", "true")
        .WithEnvironment("Gateway__Registration__GatewayUrl", gateway.GetEndpoint("http"))
        .WithEnvironment("Gateway__Registration__GrpcUrl", gateway.GetEndpoint("grpc"))
        .WithEnvironment("Gateway__Registration__RouteName", "sample-service")
        .WithEnvironment("Gateway__Registration__ClusterName", "sample-service")
        .WithEnvironment("Gateway__Registration__InstanceId", instance)
        .WithEnvironment("Gateway__Registration__AutoResolveIp", "false")
        .WithEnvironment("Gateway__Registration__UseGrpcRegistration", "true")
        .WithEnvironment("Gateway__Registration__BasicAuthUsername", "admin")
        .WithEnvironment("Gateway__Registration__BasicAuthPassword", password)
        .WithEnvironment("Gateway__Registration__HeartbeatIntervalSeconds", "5")
        .WithReference(gateway.GetEndpoint("http"))
        .WithHttpHealthCheck("/health")
        .WaitFor(gateway);
    backends.Add(backend);
    backend.WithEnvironment("Gateway__Registration__DestinationAddress", backend.GetEndpoint("http"));
}

if (builder.Configuration.GetValue<bool>("EnableServiceDiscovery"))
{
    var catalog = builder.AddProject<Projects.SampleDiscoveryCatalog>("discovery-catalog", project =>
        {
            project.ExcludeLaunchProfile = true;
            project.ExcludeKestrelEndpoints = true;
        })
        .WithHttpEndpoint(name: "http", env: "CATALOG_HTTP_PORT", isProxied: false)
        .WithEnvironment("Sample__Orchestrated", "true")
        .WithEnvironment("Sample__TelemetryDiagnostics", telemetryDiagnostics)
        .WithUrlForEndpoint("http", url =>
{
    url.Url = "/catalog";
    url.DisplayText = "HTTP JSON catalog";
})
        .WithHttpHealthCheck("/health");

    foreach (var backend in backends)
    {
        catalog.WithEnvironment($"Catalog__Backends__{backend.Resource.Name}", backend.GetEndpoint("http")).WaitFor(backend);
    }
}

IResourceBuilder<ProjectResource>? secondGateway = null;
if (builder.Configuration.GetValue<bool>("EnableSecondGateway"))
{
    secondGateway = AddGateway("gateway-secondary", false)
        .WithEnvironment("ReverseProxy__Routes__sample-service-path0__ClusterId", "sample-service")
        .WithEnvironment("ReverseProxy__Routes__sample-service-path0__Match__Path", "/api/local-service/{**catch-all}")
        .WithEnvironment("ReverseProxy__Clusters__sample-service__LoadBalancingPolicy", "RoundRobin");

    foreach (var backend in backends)
    {
        secondGateway.WithEnvironment($"ReverseProxy__Clusters__sample-service__Destinations__{backend.Resource.Name}__Address", backend.GetEndpoint("http"))
            .WaitFor(backend);
    }
}

// The default topology needs no container runtime. Opt in with EnableRedis=true.
if (builder.Configuration.GetValue<bool>("EnableRedis"))
{
    var redis = builder.AddRedis("rate-limit");
    if (topology.Legacy)
    {
        redis.WithDataVolume();
    }
    else
    {
        redis.WithDataVolume(topology.Volume("rate-limit-data"));
    }

    gateway.WithEnvironment("Gateway__RateLimit__Redis__ConnectionString", redis.Resource.ConnectionStringExpression)
        .WaitFor(redis);
    secondGateway?.WithEnvironment("Gateway__RateLimit__Redis__ConnectionString", redis.Resource.ConnectionStringExpression).WaitFor(redis);
}

foreach (var service in backends.Concat(secondGateway == null ? [gateway] : new[] { gateway, secondGateway }))
{
    // Preserve query redaction and keep AI content out of local telemetry by default.
    service.WithEnvironment("OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_DISABLE_URL_QUERY_REDACTION", "false")
        .WithEnvironment("OTEL_DOTNET_EXPERIMENTAL_HTTPCLIENT_DISABLE_URL_QUERY_REDACTION", "false")
        .WithEnvironment("OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT", "false");
}

await builder.Build().RunAsync();
