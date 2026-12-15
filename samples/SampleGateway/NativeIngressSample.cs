using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wafish.Ingress;
using Wafish.Ingress.Adapter;
using Wafish.Services;

namespace SampleGateway;

/// <summary>Explicit development-only composition of native ingress administration.</summary>
internal static class NativeIngressSample
{
    internal static Uri? Register(WebApplicationBuilder builder)
    {
        var settings = builder.Configuration.GetSection("Sample:NativeIngress");
        var provider = settings["Provider"];
        if (string.IsNullOrEmpty(provider) || provider.Equals("Yarp", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!builder.Environment.IsDevelopment() || !settings.GetValue<bool>("DedicatedInstance"))
        {
            throw new InvalidOperationException("Native ingress sample requires Development and an explicitly dedicated provider.");
        }

        var admin = LoopbackOrigin(settings["AdminUrl"]);
        var origin = LoopbackOrigin(settings["ProxyOrigin"]);
        var httpsPort = settings.GetValue<int>("HttpsPort");
        var hosts = settings.GetSection("ApprovedHosts").Get<string[]>() ?? [];
        if (httpsPort is < 1024 or > 65535 || admin.Port == origin.Port || admin.Port == httpsPort ||
            origin.Port == httpsPort || hosts.Length == 0 ||
            hosts.Any(host => !host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Native sample requires separate ports and explicitly approved .localhost hostnames.");
        }

        var directory = settings["StateDirectory"];
        var scope = settings["Scope"];
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory) ||
            !Directory.Exists(directory) || string.IsNullOrWhiteSpace(scope))
        {
            throw new ArgumentException("Configure a private existing state directory and stable deployment scope.");
        }

        IIngressCompiler compiler;
        string? dynamicDirectory = null;
        switch (provider.ToLowerInvariant())
        {
            case "caddy":
                compiler = new CaddyIngressCompiler($"127.0.0.1:{admin.Port}", internalTls: true,
                    httpsPort: httpsPort, loopbackOnly: true);
                break;
            case "traefik":
                compiler = new TraefikIngressCompiler();
                dynamicDirectory = settings["DynamicDirectory"];
                if (string.IsNullOrWhiteSpace(dynamicDirectory) || !Path.IsPathFullyQualified(dynamicDirectory) ||
                    !Directory.Exists(dynamicDirectory))
                {
                    throw new ArgumentException("Configure the dedicated Traefik dynamic directory.");
                }
                break;
            default:
                throw new ArgumentException("Select Yarp, Caddy or Traefik.");
        }

        NativeIngressOwnership? ownership = null;
        if (settings.GetValue<bool>("EnableDirectFixture"))
        {
            // This is a separate, deliberately public development fixture, not a converted YARP route.
            var directPort = settings.GetValue<int>("DirectFixturePort");
            if (directPort is < 1024 or > 65535 || directPort == admin.Port || directPort == origin.Port || directPort == httpsPort ||
                builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any(endpoint =>
                    Uri.TryCreate(endpoint["Url"], UriKind.Absolute, out var address) && address.Port == directPort))
            {
                throw new ArgumentException("Direct fixture requires a separate loopback backend port.");
            }

            var directOrigin = new Uri($"http://127.0.0.1:{directPort}/");
            ownership = new NativeIngressOwnership([
                new IngressRoute("direct-fixture", "direct.dev.localhost", [directOrigin])
            ]);
            _ = ownership.Project(GatewaySnapshot.Empty, hosts, origin);

            // Replace the default compiler and publisher with guarded versions. Do not retain an
            // unguarded registration under either interface.
            builder.Services.RemoveAll<IGatewaySnapshotCompiler>();
            builder.Services.AddSingleton<GatewaySnapshotCompiler>();
            builder.Services.AddSingleton<IGatewaySnapshotCompiler>(services =>
                new NativeIngressOwnershipCompiler(services.GetRequiredService<GatewaySnapshotCompiler>(), ownership));
            builder.Services.RemoveAll<IGatewaySnapshotPublisher>();
            builder.Services.AddSingleton<IGatewaySnapshotPublisher>(_ =>
                new NativeIngressOwnershipPublisher(ownership));
        }
        else
        {
            _ = GatewayIngressPreview.Project(GatewaySnapshot.Empty, hosts, origin);
        }
        var manageApplications = settings.GetValue<bool>("ManageApplications");
        if (manageApplications && (ownership is null || settings.GetValue<bool>("AutomaticReconciliation")))
        {
            throw new InvalidOperationException("Managed application selection requires the direct fixture and explicit synchronization, without automatic reconciliation.");
        }
        var selection = manageApplications
            ? new NativeApplicationSelection(Path.Combine(directory, "applications.json"), scope, ownership!)
            : null;

        builder.Services.AddHttpClient("NativeIngressAdmin", client =>
        {
            client.BaseAddress = admin;
            client.Timeout = TimeSpan.FromSeconds(10);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false
        });

        builder.Services.AddSingleton(services =>
        {
            var client = services.GetRequiredService<IHttpClientFactory>().CreateClient("NativeIngressAdmin");
            IIngressDeploymentTarget target = compiler.Name == "Caddy"
                ? new CaddyDeploymentTarget(client)
                : new TraefikDeploymentTarget(new TraefikConfigurationWriter(dynamicDirectory!), client);
            var journal = new FileIngressDeploymentJournal(Path.Combine(directory, "deployment.json"));
            var coordinator = new IngressDeploymentCoordinator(compiler, target, journal: journal, journalScope: scope);
            return new GatewayIngressSynchronizer(services.GetRequiredService<IGatewaySnapshotPublisher>(),
                coordinator, hosts, origin, ownership, selection);
        });
        if (settings.GetValue<bool>("AutomaticReconciliation"))
        {
            builder.Services.AddHostedService<NativeIngressReconciliationWorker>();
        }
        return origin;
    }

    /// <summary>Limits the disposable proxy fixture to the sample application endpoint, not the control plane.</summary>
    internal static void RestrictFixtureProxy(WebApplication app, Uri origin)
    {
        app.Use(async (context, next) =>
        {
            if (context.Connection.LocalPort == origin.Port &&
                (!HttpMethods.IsGet(context.Request.Method) ||
                 !string.Equals(context.Request.Path.Value, "/api/local-service/instance", StringComparison.Ordinal)))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (context.Connection.LocalPort == origin.Port)
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers["X-Wafish-Inline-Fixture"] = "true";
                    return Task.CompletedTask;
                });
            }

            await next(context);
        });
    }

    private static Uri LoopbackOrigin(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp ||
            uri.Host != "127.0.0.1" || uri.Port is < 1024 or > 65535 || uri.AbsolutePath != "/" ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
        {
            throw new ArgumentException("Native sample requires an explicit high-port HTTP loopback origin.");
        }
        return uri;
    }
}
