using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Infrastructure.Auth;
using Wafish.Runtime.Management;
using Wafish.Services;

namespace Wafish.Administration.Management;

/// <summary>
/// Describes the operator sign-in requirements and installed console features.
/// </summary>
internal static class ConsoleEndpoints
{
    /// <summary>
    /// Maps discovery under the configured administration prefix.
    /// </summary>
    /// <param name="endpoints">The administration host route builder.</param>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var dashboard = endpoints.ServiceProvider.GetRequiredService<IOptions<DashboardOptions>>().Value;
        var prefix = "/" + dashboard.RoutePrefix.Trim('/') + "/api/console/v1";
        endpoints.MapGet(prefix + "/bootstrap", (HttpContext context, ControlPlaneAccessPolicy policy) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!policy.IsAllowed(context, dashboard.Auth.AuthMode == DashboardAuthMode.None && dashboard.Auth.AuthorizeRequest == null))
            {
                return Results.StatusCode(403);
            }

            return Results.Json(new
            {
                protocol = 1,
                authMode = dashboard.Auth.AuthMode.ToString(),
                apiKeyHeader = dashboard.Auth.ApiKeyHeaderName,
                webAuthn = dashboard.Auth.WebAuthn.Enabled,
                locale = dashboard.Locale
            });
        });
        endpoints.MapGet(prefix + "/capabilities", (HttpContext context, IConfiguration configuration) =>
            ControllerEndpoints.AdminAsync(context, DashboardPermission.Read, () =>
            {
                var services = context.RequestServices;
                var features = services.GetService<AdministrationFeatures>();
                var controller = services.GetService<ControllerProcessRole>() != null;
                var managed = services.GetService<ManagedGatewayOptions>();
                var identity = configuration["Gateway:Console:DisplayName"];
                return Task.FromResult<object>(new
                {
                    protocol = 1,
                    identity = identity ?? managed?.GatewayId ?? Environment.MachineName,
                    role = controller ? "controller" : managed == null ? "standalone" : "managed",
                    controller,
                    ai = features?.Ai ?? false,
                    mcp = features?.Mcp ?? false,
                    messaging = services.GetRequiredService<LinkGenerator>().GetPathByName("Wafish.Messaging.Websites", values: null) != null,
                    mediaSources = MediaSourceEndpoints.Available(services),
                    visitorProviders = services.GetService<VisitorProviderAdministrationOptions>() != null,
                    nativeIngress = !controller && managed == null && services.GetRequiredService<LinkGenerator>().GetPathByName("Wafish.Ingress.Status", values: null) != null
                });
            }));
    }
}
