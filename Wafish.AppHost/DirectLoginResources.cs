using Microsoft.Extensions.Configuration;

namespace Wafish.AppHost;

/// <summary>
/// Adds the resources needed to run the direct visitor login sample in Aspire.
/// </summary>
internal static class DirectLoginResources
{
    /// <summary>
    /// Adds direct login to the current configuration or collection.
    /// </summary>
    /// <param name="builder">The host builder to configure.</param>
    /// <param name="topology">The topology used for direct login resources.</param>
    /// <param name="github">The github used for direct login resources.</param>
    /// <param name="google">The google used for direct login resources.</param>
    internal static void AddDirectLogin(this IDistributedApplicationBuilder builder, TopologyState topology, bool github, bool google)
    {
        var port = builder.Configuration.GetValue("ExternalLogin:GatewayPort", 7443);
        var origin = $"https://localhost:{port}";
        // Combined mode preserves existing GitHub resources, accounts, and sessions.
        var prefix = github ? "github" : "google";
        var sessions = builder.AddRedis(prefix + "-sessions", password: builder.AddParameter(topology.Parameter(prefix + "-redis-password"),
            new GenerateParameterDefault { MinLength = 32 }, secret: true, persist: true));
        var site = builder.AddProject<Projects.SampleExternalLogin>(prefix + "-static", options => options.ExcludeLaunchProfile = true)
            .WithHttpsEndpoint().WithEnvironment("Sample__Role", "static");
        var api = builder.AddProject<Projects.SampleExternalLogin>(prefix + "-support", options => options.ExcludeLaunchProfile = true)
            .WithHttpsEndpoint().WithEnvironment("Sample__Role", "api")
            .WithEnvironment("Sample__Issuer", origin + "/_wafish/auth")
            .WithEnvironment("Sample__TokenMetadata", origin + "/_wafish/auth/token-metadata");
        var gateway = builder.AddProject<Projects.SampleExternalLogin>(prefix + "-gateway", options => options.ExcludeLaunchProfile = true)
            .WithHttpsEndpoint(port: port, isProxied: false)
            .WithEnvironment("Sample__Role", "gateway")
            .WithEnvironment("Sample__ApiOrigin", api.GetEndpoint("https"))
            .WithEnvironment("Sample__SigningKeyPath", Path.Combine(topology.DataDirectory, prefix + "-api-signing.pem"))
            .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
            .WithEnvironment("Sample__StaticOrigin", site.GetEndpoint("https"))
            .WithEnvironment("Gateway__Storage__Sqlite__ConnectionString", $"Data Source={Path.Combine(topology.DataDirectory, prefix + "-gateway.db")}")
            .WithEnvironment("Gateway__ExternalLogin__RedisConnectionReference", "Secrets:VisitorRedis")
            .WithEnvironment("Secrets__VisitorRedis", sessions.Resource.ConnectionStringExpression)
            .WithEnvironment("Gateway__ExternalLogin__Namespace", prefix + "-" + topology.Id)
            .WithEnvironment("Gateway__ExternalLogin__KeyRingPath", Path.Combine(topology.DataDirectory, prefix + "-keys"))
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__Id", "website")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__EnableAccountLinking", builder.Configuration.GetValue<bool>("EnableVisitorAccountLinking") ? "true" : "false")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__Origin", origin)
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTokens__SigningKeyReference", "Secrets:VisitorSigningKey")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTargets__0__Id", "support")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTargets__0__Audience", "support-api")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTargets__0__Origins__0", api.GetEndpoint("https"))
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTargets__0__RequiredScopes__0", "support:write")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTargets__0__TokenMode", "WafishIssued")
            .WithEnvironment("Gateway__ExternalLogin__Sites__0__ApiTargets__0__ApplicationPolicy", "support-user")
            .WithHttpHealthCheck("/ready", endpointName: "https")
            .WithUrlForEndpoint("https", url =>
{
    url.Url = "/";
    url.DisplayText = github && google ? "GitHub and Google visitor login" : github ? "GitHub visitor login" : "Google visitor login";
})
            .WaitFor(sessions).WaitFor(site).WaitFor(api);
        AddDirectProviders(builder, gateway, github, google, 0);
    }

    /// <summary>
    /// Registers the selected external providers after any local identity provider.
    /// </summary>
    internal static void AddDirectProviders(IDistributedApplicationBuilder builder, IResourceBuilder<Aspire.Hosting.ApplicationModel.ProjectResource> gateway,
        bool github, bool google, int index)
    {
        if (github)
        {
            AddProvider("github", "GitHub", index++);
        }

        if (google)
        {
            AddProvider("google", "Oidc", index);
            gateway.WithEnvironment($"Gateway__ExternalLogin__Sites__0__Providers__{index}__Authority", "https://accounts.google.com");

            foreach (var (scope, scopeIndex) in new[] { "openid", "profile", "email" }.Select((scope, scopeIndex) => (scope, scopeIndex)))
            {
                gateway.WithEnvironment($"Gateway__ExternalLogin__Sites__0__Providers__{index}__Scopes__{scopeIndex}", scope);
            }
        }

        void AddProvider(string id, string type, int providerIndex)
        {
            var key = $"Gateway__ExternalLogin__Sites__0__Providers__{providerIndex}__";
            var environment = id.ToUpperInvariant();
            gateway.WithEnvironment(key + "Id", id).WithEnvironment(key + "Type", type)
                .WithEnvironment(key + "DisplayName", id == "github" ? "GitHub" : "Google")
                .WithEnvironment(key + "ClientIdReference", environment + "_CLIENT_ID")
                .WithEnvironment(key + "ClientSecretReference", environment + "_CLIENT_SECRET")
                .WithEnvironment(environment + "_CLIENT_ID", builder.AddParameter(id + "-client-id", secret: true))
                .WithEnvironment(environment + "_CLIENT_SECRET", builder.AddParameter(id + "-client-secret", secret: true));
        }
    }
}
