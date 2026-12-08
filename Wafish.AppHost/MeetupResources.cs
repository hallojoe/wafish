using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Configuration;

namespace Wafish.AppHost;

/// <summary>
/// Runs one community with persistent bookings and an isolated visitor identity store.
/// </summary>
internal static class MeetupResources
{
    /// <summary>
    /// Registers the meetup resources for one selected community.
    /// </summary>
    /// <param name="builder">The current AppHost builder.</param>
    /// <param name="topology">The isolated storage and parameter namespace.</param>
    internal static void AddMeetup(this IDistributedApplicationBuilder builder, TopologyState topology)
    {
        var community = builder.Configuration["Community"] ?? "FoodClub";
        if (community is not ("FoodClub" or "DeveloperGroup"))
        {
            throw new ArgumentException("Select FoodClub or DeveloperGroup.");
        }

        var prefix = "meetup-" + community.ToLowerInvariant();
        var directory = Path.Combine(topology.DataDirectory, prefix);
        var output = Path.Combine(directory, "site");
        var port = builder.Configuration.GetValue("ExternalLogin:GatewayPort", 7443);
        var identityPort = builder.Configuration.GetValue("ExternalLogin:IdentityPort", 7444);
        var hostname = builder.Configuration["ExternalLogin:GatewayHost"] ?? community.ToLowerInvariant() + ".dev.localhost";
        var origin = new UriBuilder(Uri.UriSchemeHttps, hostname, port).Uri.GetLeftPart(UriPartial.Authority);
        var identity = $"https://localhost:{identityPort}";
        var authority = identity + "/realms/wafish";
        var sitePath = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "../samples/Meetup/Site"));
        var build = builder.AddExecutable("astro-build", "node", sitePath, "build.mjs")
            .WithEnvironment("Community", community)
            .WithEnvironment("MEETUP_WORK", Path.Combine(directory, "astro"))
            .WithEnvironment("MEETUP_OUTPUT", output);
        var database = builder.AddPostgres("meetup-postgres", password: Secret("db-password"))
            .WithImageTag("18.1").WithDataVolume(topology.Volume(prefix + "-postgres")).AddDatabase("meetup");
        var mail = builder.AddContainer("mailpit", "docker.io/axllent/mailpit", "v1.31.2")
            .WithHttpEndpoint(targetPort: 8025, name: "inbox")
            .WithEndpoint(targetPort: 1025, name: "smtp")
            .WithUrlForEndpoint("inbox", url => url.DisplayText = "Mailpit inbox");
        var site = Service("meetup-site", "site").WithEnvironment("SitePath", output).WaitForCompletion(build);
        var api = Service("signup-api", "api").WithReference(database).WaitFor(database)
            .WithEnvironment("SitePath", output).WithEnvironment("Issuer", origin + "/_wafish/auth").WaitForCompletion(build);
        var messagingSecret = Secret("mail-key");

        var sessions = builder.AddRedis("meetup-sessions", password: Secret("redis-password"));
        var clientSecret = Secret("client-secret");
#pragma warning disable ASPIRECERTIFICATES001
        var keycloak = builder.AddKeycloak("meetup-identity", adminPassword: Secret("admin-password"))
            .WithImageTag("26.6.4").WithRealmImport(Path.Combine(builder.AppHostDirectory, "MeetupRealm"))
            .WithHttpsEndpoint(port: identityPort, targetPort: 8443, isProxied: false)
            .WithHttpsCertificateConfiguration(context =>
            {
                context.EnvironmentVariables["KC_HTTPS_CERTIFICATE_FILE"] = context.CertificatePath;
                context.EnvironmentVariables["KC_HTTPS_CERTIFICATE_KEY_FILE"] = context.KeyPath;
                return Task.CompletedTask;
            })
            .WithEnvironment("KC_HOSTNAME", identity)
            .WithEnvironment("WAFISH_GATEWAY_ORIGIN", origin)
            .WithEnvironment("WAFISH_CLIENT_SECRET", clientSecret);
#pragma warning restore ASPIRECERTIFICATES001
        foreach (var user in new[] { "sam", "alex", "host" })
        {
            keycloak.WithEnvironment("MEETUP_" + user.ToUpperInvariant() + "_PASSWORD", Secret(user + "-password"));
        }

        const string website = "Gateway__ExternalLogin__Sites__0__";
        var gateway = builder.AddProject<Projects.SampleExternalLogin>("meetup-gateway", o => o.ExcludeLaunchProfile = true)
            .WithHttpsEndpoint(port: port, isProxied: false)
            .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
            .WithEnvironment("Sample__Meetup", "true")
            .WithEnvironment("Logging__LogLevel__Microsoft.AspNetCore.Hosting.Diagnostics", "Warning")
            .WithReference(database)
            .WithEnvironment("Gateway__Dashboard__Auth__AuthMode", "ApiKey")
            .WithEnvironment("Gateway__Dashboard__Auth__ApiKey", Secret("console-key"))
            .WithEnvironment("Gateway__Dashboard__Auth__JwtSecret", Secret("console-jwt"))
            .WithEnvironment("Gateway__Dashboard__Auth__TwoFactorStatePath", Path.Combine(directory, "twofactor.json"))
            .WithEnvironment("Gateway__Messaging__Websites__meetup__MailpitInbox", mail.GetEndpoint("inbox"))
            .WithEnvironment("Sample__SmtpHost", mail.GetEndpoint("smtp").Property(EndpointProperty.Host))
            .WithEnvironment("Sample__SmtpPort", mail.GetEndpoint("smtp").Property(EndpointProperty.Port))
            .WithEnvironment("Gateway__Messaging__Websites__meetup__Origin", origin)
            .WithEnvironment("Gateway__Messaging__Websites__meetup__CredentialReferences__mail-signing", "Secrets:MeetupMailSigning")
            .WithEnvironment("Gateway__Messaging__Websites__meetup__Clients__booking__SecretReference", "Secrets:Booking")
            .WithEnvironment("Gateway__Messaging__Websites__meetup__Clients__booking__Templates__0", "booking.notification")
            .WithEnvironment("Secrets__Booking", messagingSecret)
            .WithEnvironment("Sample__HostIssuer", authority)
            .WithEnvironment("Sample__HostSubject", "21cbefa3-0914-46db-8377-6bfb8d655003")
            .WithEnvironment("Sample__SigningKeyPath", Path.Combine(directory, "signing.pem"))
            .WithEnvironment("Sample__StaticOrigin", site.GetEndpoint("https"))
            .WithEnvironment("Sample__ApiOrigin", api.GetEndpoint("https"))
            .WithEnvironment("Gateway__Storage__Sqlite__ConnectionString", $"Data Source={Path.Combine(directory, "gateway.db")}")
            .WithEnvironment("Gateway__ExternalLogin__RedisConnectionReference", "Secrets:Redis")
            .WithEnvironment("Secrets__Redis", sessions.Resource.ConnectionStringExpression)
            .WithEnvironment("Gateway__ExternalLogin__Namespace", topology.Id + "-" + prefix)
            .WithEnvironment("Gateway__ExternalLogin__KeyRingPath", Path.Combine(directory, "keys"))
            .WithEnvironment(website + "Id", "website")
            .WithEnvironment(website + "Origin", origin)
            .WithEnvironment(website + "ApiTokens__SigningKeyReference", "Secrets:VisitorSigningKey")
            .WithEnvironment(website + "Providers__0__Id", "keycloak")
            .WithEnvironment(website + "Providers__0__DisplayName", "Community demo")
            .WithEnvironment(website + "Providers__0__ClientId", "wafish")
            .WithEnvironment(website + "Providers__0__ClientSecretReference", "Secrets:Client")
            .WithEnvironment("Secrets__Client", clientSecret)
            .WithEnvironment(website + "Providers__0__Authority", authority)
            .WithEnvironment(website + "Providers__0__Scopes__0", "openid")
            .WithEnvironment(website + "Providers__0__Scopes__1", "profile")
            .WithHttpHealthCheck("/ready", endpointName: "https")
            .WithUrlForEndpoint("https", url =>
            {
                url.Url = origin;
                url.DisplayText = "Meetup homepage";
            })
            .WaitFor(site).WaitFor(api).WaitFor(sessions).WaitFor(keycloak);
        Service("message-worker", "worker").WithReference(database).WaitFor(gateway)
            .WithEnvironment("MessagingOrigin", origin)
            .WithEnvironment("MessagingCredential", messagingSecret);
        AddTarget(0, "support", "support-user", "meetup:book");
        AddTarget(1, "hosts", "meetup-host", "meetup:host");
        DirectLoginResources.AddDirectProviders(builder, gateway, builder.Configuration.GetValue<bool>("EnableGitHubLogin"),
            builder.Configuration.GetValue<bool>("EnableGoogleLogin"), 1);

        IResourceBuilder<ProjectResource> Service(string name, string role) =>
            builder.AddProject<Projects.Meetup>(name, o => o.ExcludeLaunchProfile = true)
                .WithHttpsEndpoint().WithEnvironment("Role", role).WithHttpHealthCheck("/ready", endpointName: "https");

        IResourceBuilder<ParameterResource> Secret(string name) =>
            builder.AddParameter(topology.Parameter(prefix + "-" + name), new GenerateParameterDefault { MinLength = 32 }, secret: true, persist: true);

        void AddTarget(int index, string id, string policy, string scope)
        {
            var key = website + $"ApiTargets__{index}__";
            gateway.WithEnvironment(key + "Id", id).WithEnvironment(key + "ApplicationPolicy", policy)
                .WithEnvironment(key + "Audience", "meetup-api").WithEnvironment(key + "TokenMode", "WafishIssued")
                .WithEnvironment(key + "RequiredScopes__0", scope).WithEnvironment(key + "Origins__0", api.GetEndpoint("https"));
        }
    }
}
