using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Infrastructure.Auth;
using Wafish.Plugin.Media;
using Wafish.Runtime.Management;

namespace Wafish.Administration.Management;

/// <summary>
/// Maps the protected source editor when a combined host or controller declares media sources.
/// </summary>
public static class MediaSourceEndpoints
{
    public static bool Available(IServiceProvider services) => services.GetService<ManagedGatewayOptions>() == null &&
        (services.GetService<IServiceProviderIsService>()?.IsService(typeof(MediaCatalog)) == true ||
        services.GetService<ControllerProcessRole>() != null && services.GetRequiredService<IConfiguration>().GetSection("Gateway:Media:Groups").Exists());

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        if (!Available(endpoints.ServiceProvider))
        {
            return;
        }
        var prefix = "/" + endpoints.ServiceProvider.GetRequiredService<IOptions<DashboardOptions>>().Value.RoutePrefix.Trim('/') + "/api/media-sources/{scope}";
        if (endpoints.ServiceProvider.GetService<ControllerProcessRole>() == null)
        {
            endpoints.MapGet(prefix + "/names", (HttpContext context, string scope, MediaCatalog catalog) =>
                ControllerEndpoints.AdminAsync(context, DashboardPermission.Read, () => Task.FromResult<object>(
                    scope == "local" ? catalog.Names.Order(StringComparer.Ordinal).ToArray() : throw new ArgumentException("Invalid media scope."))));
        }
        endpoints.MapGet(prefix, (HttpContext context, string scope, MediaSourceAdministration admin) =>
            ControllerEndpoints.AdminAsync(context, DashboardPermission.CredentialManagement, () => admin.StatusAsync(scope, context.RequestAborted)));
        foreach (var save in new[] { false, true })
        {
            endpoints.MapPost(prefix + (save ? "/draft" : "/validate"), (HttpContext context, string scope, MediaSourceAdministration admin) =>
                ControllerEndpoints.AdminAsync(context, DashboardPermission.CredentialManagement, async () => await admin.EditAsync(scope,
                    await ControllerEndpoints.BodyAsync<MediaSourceEdit>(context), DashboardPermissionService.Actor(context), save, context.RequestAborted)));
        }
        endpoints.MapPost(prefix + "/activate", (HttpContext context, string scope, MediaSourceAdministration admin) =>
            ControllerEndpoints.AdminAsync(context, DashboardPermission.CredentialManagement, async () => await admin.ActivateAsync(scope,
                await ControllerEndpoints.BodyAsync<MediaSourceActivation>(context), DashboardPermissionService.Actor(context), context.RequestAborted)));
    }
}
