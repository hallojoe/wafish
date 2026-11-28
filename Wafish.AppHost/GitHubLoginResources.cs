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
            .WithHttpsEndpoint().WithEnvironment("Sample__Role", "static");
        var api = builder.AddProject<Projects.SampleExternalLogin>("github-support", options => options.ExcludeLaunchProfile = true)
            .WithHttpsEndpoint().WithEnvironment("Sample__Role", "api")
            .WithEnvironment("Sample__Issuer", origin + "/_wafish/auth")
            .WithEnvironment("Sample__TokenMetadata", origin + "/_wafish/auth/token-metadata");
        builder.AddProject<Projects.SampleExternalLogin>("github-gateway", options => options.ExcludeLaunchProfile = true)
            .WithHttpsEndpoint(port: port, isProxied: false)
            .WithEnvironment("Sample__Role", "gateway")
            .WithEnvironment("Sample__ApiOrigin", api.GetEndpoint("https"))
            .WithEnvironment("Sample__SigningKeyPath", Path.Combine(topology.DataDirectory, "github-api-signing.pem"))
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
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTokens__SigningKeyReference", "Secrets:VisitorSigningKey")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTargets__0__Id", "support")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTargets__0__Audience", "support-api")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTargets__0__Origins__0", api.GetEndpoint("https"))
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTargets__0__RequiredScopes__0", "support:write")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTargets__0__TokenMode", "WafishIssued")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTargets__0__ApplicationPolicy", "support-user")
            .WithEnvironment("GITHUB_CLIENT_ID", clientId)
            .WithEnvironment("GITHUB_CLIENT_SECRET", clientSecret)
            .WithHttpHealthCheck("/ready", endpointName: "https")
            .WithUrlForEndpoint("https", url => { url.Url = "/"; url.DisplayText = "GitHub visitor login"; })
            .WaitFor(sessions).WaitFor(site).WaitFor(api);
    }
}
