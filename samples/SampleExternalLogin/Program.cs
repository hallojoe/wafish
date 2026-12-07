using Wafish.Dashboard.Infrastructure.Plugin;
using System.Security.Claims;
using Wafish.Plugin.ExternalLogin;
using Wafish.Runtime;
using Wafish.Messaging;
using Wafish.Messaging.Besitos;
using Wafish.Administration;
using Wafish.Messaging.Administration;
using Wafish.ReactUi;
using Wafish.Services;
using Wafish.Serialization;
using Wafish.Storage;
using Wafish.Storage.Entities;
using Wafish.Storage.Sqlite;

var builder = WebApplication.CreateBuilder(args);
var role = builder.Configuration["Sample:Role"] ?? "gateway";
var meetup = builder.Configuration.GetValue<bool>("Sample:Meetup");
var supportEnabled = builder.Configuration.GetValue("Sample:EnableSupportApi", true);
if (meetup && role == "gateway")
{
    builder.ConfigureOpenTelemetry();
}

if (role == "gateway" && builder.Configuration["Sample:SigningKeyPath"] is { } keyPath)
{
    if (!builder.Environment.IsDevelopment() || !Path.IsPathFullyQualified(keyPath))
    {
        throw new InvalidOperationException("Generated sample signing keys require Development and an absolute path.");
    }

    var secretValues = new Dictionary<string, string?> { ["Secrets:VisitorSigningKey"] = ReadSampleKey(keyPath) };
    if (meetup)
    {
        secretValues["Secrets:MeetupMailSigning"] = ReadSampleKey(Path.Combine(Path.GetDirectoryName(keyPath)!, "mail-signing.pem"));
    }
    builder.Configuration.AddInMemoryCollection(secretValues);
}
if (role == "api")
{
    builder.Services.AddAuthentication("Bearer").AddJwtBearer("Bearer", options =>
    {
        options.Authority = builder.Configuration["Sample:Authority"];
        if (builder.Configuration["Sample:TokenMetadata"] is { } metadata)
        {
            options.MetadataAddress = metadata;
            options.TokenValidationParameters.ValidIssuer = builder.Configuration["Sample:Issuer"];
            options.TokenValidationParameters.ValidAlgorithms = [Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256];
            options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
        }
        options.TokenValidationParameters.ValidateIssuer = true;
        options.TokenValidationParameters.ValidateAudience = true;
        options.TokenValidationParameters.ValidateLifetime = true;
        options.Audience = "support-api";
        options.MapInboundClaims = false;
    });
    builder.Services.AddAuthorization(options => options.AddPolicy("support", policy => policy.RequireAuthenticatedUser()
        .RequireAssertion(context => context.User.FindAll("scope").SelectMany(c => c.Value.Split(' ')).Contains("support:write"))));
}
else if (role == "gateway")
{
    builder.Services.AddWafishStorage().AddWafishRuntime();
    if (meetup)
    {
        builder.Services.AddWafishReactUi();
        builder.Services.AddWafishMessaging().AddWafishMessagingBesitos(builder.Configuration.GetConnectionString("meetup")
            ?? throw new InvalidOperationException("Set the Meetup PostgreSQL connection."));
    }
    builder.Services.AddWafishExternalLogin(builder.Configuration, builder.Environment);
    builder.Services.AddAuthorization(options =>
    {
        options.AddPolicy("visitor-initializing", policy => policy.RequireAssertion(_ => false));
        if (meetup)
        {
            options.AddPolicy("meetup-host", policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
                context.User.FindAll("sub").Any(claim => claim.Value == builder.Configuration["Sample:HostSubject"] &&
                    claim.Issuer == builder.Configuration["Sample:HostIssuer"])));
        }

        options.AddPolicy("support-user", policy => policy.RequireAuthenticatedUser());
    });
}
var app = builder.Build();
var ready = role != "gateway";
app.Use(async (context, next) =>
{
    if (!ready)
    {
        context.Response.StatusCode = 503;
    }
    else
    {
        await next(context);
    }
});
app.MapGet("/ready", () => Results.Ok());
if (role == "static")
{
    app.MapGet("/sample-capabilities", () => new { supportApi = supportEnabled });
    app.UseDefaultFiles();
    app.UseStaticFiles();
}
else if (role == "api")
{
    app.UseAuthentication();
    app.UseAuthorization();
    app.MapPost("/api/support/tickets", (ClaimsPrincipal user) => Results.Json(new { id = Guid.NewGuid(), submittedBy = user.FindFirst("sub")?.Value }, statusCode: 201)).RequireAuthorization("support");
}
else if (role == "gateway")
{
    if (meetup)
    {
        app.MapWafishAdministration();
        app.MapWafishReactUi();
        app.MapWafishMessagingAdministration();
        app.MapWafishMessaging();
        var templates = app.Services.GetRequiredService<EmailTemplates>();
        var mailpit = new EmailProvider(app.Configuration["Sample:SmtpHost"]!, app.Configuration.GetValue<int>("Sample:SmtpPort"),
            "Loopback", "meetup@example.test", "Meetup");
        var existing = await templates.GetProviderAsync("meetup", MessagePurpose.Transactional);
        // Aspire can assign a new port when the local Mailpit resource restarts.
        if (existing == null || existing == (mailpit with { Port = existing.Port }))
        {
            await templates.SetProviderAsync("meetup", MessagePurpose.Transactional, mailpit);
        }
        if (await templates.LatestVersionAsync("meetup", "booking.notification", "en") == 0)
        {
            await templates.PublishAsync("meetup", "booking.notification", "en", new("{{subject}}", "{{details}}"));
        }
    }
    app.UseWafishGateway();
}
else
{
    throw new InvalidOperationException("Unknown external login sample role.");
}

if (role == "gateway")
{
    var authority = new Uri(builder.Configuration["Gateway:ExternalLogin:Sites:0:Origin"]!).Authority;

    var routes = new[] { ("private", "/logged-in/{**catch-all}", "static", "page", 0), ("support", "/api/support/{**catch-all}", "support", "api", 0), ("public", "/{**catch-all}", "static", "", 100) };
    if (meetup)
    {
        routes = [("private", "/logged-in/{**path}", "static", "page", 0),
            ("host-page", "/logged-in/host/{**path}", "static", "page", -1),
            ("events", "/api/events", "support", "", 0),
            ("bookings", "/api/me/{**path}", "support", "api", 0),
            ("hosts", "/api/host/{**path}", "support", "api", 0),
            ("public", "/{**path}", "static", "", int.MaxValue)];
    }

    // Aspire assigns new backend ports on restart. Reconcile sample-owned destinations before persisted routes are validated.
    var clusters = app.Services.GetRequiredService<IClusterRepository>();

    foreach (var (id, address) in new[] { ("static", builder.Configuration["Sample:StaticOrigin"]!), ("support", builder.Configuration["Sample:ApiOrigin"]!) })
    {
        if (id == "support" && !supportEnabled)
        {
            continue;
        }

        if (await clusters.GetClusterAsync(id) != null)
        {
            await clusters.SaveDestinationsAsync(id, [new() { DestinationId = id, ClusterId = id, Address = address }]);
        }
    }

    if (meetup)
    {
        // Persist the selected authority before startup validates the existing visitor login bindings.
        var routeStore = app.Services.GetRequiredService<IRouteRepository>();
        var ownedIds = routes.Select(route => route.Item1).ToHashSet(StringComparer.Ordinal);
        var changed = new List<RouteEntity>();
        foreach (var stored in await routeStore.GetAllRoutesAsync())
        {
            if (ownedIds.Contains(stored.RouteId) && YarpJsonConfig.DeserializeRoute(stored.ConfigJson) is { } route &&
                route.Match.Hosts is [var previous] && !string.Equals(previous, authority, StringComparison.OrdinalIgnoreCase))
            {
                stored.ConfigJson = YarpJsonConfig.SerializeRoute(route with { Match = route.Match with { Hosts = [authority] } });
                changed.Add(stored);
            }
        }

        if (changed.Count > 0)
        {
            await routeStore.SaveRoutesAsync(changed);
        }
    }

    await app.StartAsync();
    var config = app.Services.GetRequiredService<IDynamicYarpConfigService>();

    foreach (var (id, address) in new[] { ("static", builder.Configuration["Sample:StaticOrigin"]!), ("support", builder.Configuration["Sample:ApiOrigin"]!) })
    {
        if (id == "support" && !supportEnabled)
        {
            continue;
        }

        var result = await config.TryAddClusterConfig(new() { ClusterId = id, Destinations = new Dictionary<string, Yarp.ReverseProxy.Configuration.DestinationConfig> { [id] = new() { Address = address } } });
        if (!result.Success)
        {
            throw new InvalidOperationException("Could not seed the external login sample cluster.");
        }
    }

    foreach (var (id, path, cluster, mode, order) in routes)
    {
        if (id == "support" && !supportEnabled)
        {
            continue;
        }

        var route = new Yarp.ReverseProxy.Configuration.RouteConfig { RouteId = id, ClusterId = cluster, Order = order, AuthorizationPolicy = mode.Length == 0 ? null : "visitor-initializing", Match = new() { Hosts = [authority], Path = path } };
        var result = await config.TryAddRouteConfig(route);
        if (!result.Success)
        {
            throw new InvalidOperationException("Could not seed the external login sample route.");
        }

        if (mode.Length == 0)
        {
            continue;
        }

        var stored = (await app.Services.GetRequiredService<IRouteRepository>().GetAllRoutesAsync()).Single(r => r.RouteId == id);
        var existing = (await app.Services.GetRequiredService<IPluginConfigurationRepository>().GetBindingsAsync()).FirstOrDefault(b => b.PluginId == "external-login" && b.RouteUid == stored.RouteUid);
        await app.Services.GetRequiredService<IPluginBindingMutationService>().UpsertAsync(new()
        {
            Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
            PluginId = "external-login",
            PluginVersion = "1.0",
            Scope = PluginBindingScope.Route,
            ScopeId = id,
            RouteUid = stored.RouteUid,
            ConfigJson = System.Text.Json.JsonSerializer.Serialize(new { site = "website", mode, apiTarget = mode == "api" ? (id == "hosts" ? "hosts" : "support") : null })
        });
        if (!(await config.TryAddRouteConfig(route with { AuthorizationPolicy = id == "host-page" ? "meetup-host" : null })).Success)
        {
            throw new InvalidOperationException("Could not activate the protected sample route.");
        }
    }
}
else
{
    await app.StartAsync();
}
ready = true;
await app.WaitForShutdownAsync();

static string ReadSampleKey(string keyPath)
{
    Directory.CreateDirectory(Path.GetDirectoryName(keyPath)!);
    if (!File.Exists(keyPath))
    {
        using var rsa = System.Security.Cryptography.RSA.Create(3072);
        using var stream = new FileStream(keyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        using var writer = new StreamWriter(stream);
        writer.Write(rsa.ExportRSAPrivateKeyPem());
    }
    return File.ReadAllText(keyPath);
}
