using Microsoft.Extensions.Configuration;

namespace Wafish.AppHost;

internal static class GitHubLoginResources
{
    internal static void AddGitHubLogin(this IDistributedApplicationBuilder builder, TopologyState topology)
    {
        var port = builder.Configuration.GetValue("ExternalLogin:GatewayPort", 7443);
        var origin = $"https://localhost:{port}";
        // User-owned OAuth credentials have fixed names; generated resources remain topology-scoped.
        var clientId = builder.AddParameter("github-client-id", secret: true);
        var clientSecret = builder.AddParameter("github-client-secret", secret: true);
        var sessions = builder.AddRedis("github-sessions", password: builder.AddParameter(topology.Parameter("github-redis-password"),
            new GenerateParameterDefault { MinLength = 32 }, secret: true, persist: true));
        var site = builder.AddProject<Projects.SampleExternalLogin>("github-static", options => options.ExcludeLaunchProfile = true)
            .WithHttpsEndpoint().WithEnvironment("Sample__Role", "static")
            .WithEnvironment("Sample__EnableSupportApi", "false");
        builder.AddProject<Projects.SampleExternalLogin>("github-gateway", options => options.ExcludeLaunchProfile = true)
            .WithHttpsEndpoint(port: port, isProxied: false)
            .WithEnvironment("Sample__Role", "gateway")
            .WithEnvironment("Sample__EnableSupportApi", "false")
            .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
            .WithEnvironment("Sample__StaticOrigin", site.GetEndpoint("https"))
            .WithEnvironment("Gateway__Storage__Sqlite__ConnectionString", $"Data Source={Path.Combine(topology.DataDirectory, "github-gateway.db")}")
            .WithEnvironment("Gateway__ExternalLogin__RedisConnectionReference", "Secrets:VisitorRedis")
            .WithEnvironment("Secrets__VisitorRedis", sessions.Resource.ConnectionStringExpression)
            .WithEnvironment("Gateway__ExternalLogin__Namespace", "github-" + topology.Id)
            .WithEnvironment("Gateway__ExternalLogin__KeyRingPath", Path.Combine(topology.DataDirectory, "github-keys"))
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__Id", "website")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__Origin", origin)
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__Providers__0__Id", "github")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__Providers__0__Type", "GitHub")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__Providers__0__DisplayName", "GitHub")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__Providers__0__ClientIdReference", "GITHUB_CLIENT_ID")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__Providers__0__ClientSecretReference", "GITHUB_CLIENT_SECRET")
            .WithEnvironment("GITHUB_CLIENT_ID", clientId)
            .WithEnvironment("GITHUB_CLIENT_SECRET", clientSecret)
            .WithHttpHealthCheck("/ready", endpointName: "https")
            .WithUrlForEndpoint("https", url => { url.Url = "/"; url.DisplayText = "GitHub visitor login"; })
            .WaitFor(sessions).WaitFor(site);
    }
}
