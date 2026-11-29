using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Infrastructure.Auth;
namespace Wafish.Administration.Management;

/// <summary>
/// Maps administration operations for editing and activating visitor identity providers.
/// </summary>
public static class VisitorProviderEndpoints
{
    /// <summary>
    /// Maps Wafish visitor providers to the form expected by the caller.
    /// </summary>
    /// <param name="endpoints">The route builder that receives the endpoint mappings.</param>
    public static IEndpointRouteBuilder MapWafishVisitorProviders(this IEndpointRouteBuilder endpoints)
    {
        if (endpoints.ServiceProvider.GetService<VisitorProviderAdministrationOptions>() == null)
        {
            return endpoints;
        }

        var prefix = "/" + endpoints.ServiceProvider.GetRequiredService<IOptions<DashboardOptions>>().Value.RoutePrefix.Trim('/') + "/api/visitor-providers/{scope}";
        endpoints.MapGet(prefix, (HttpContext context, string scope, VisitorProviderAdministration providers) => ControllerEndpoints.AdminAsync(context,
            DashboardPermission.CredentialManagement, () => providers.StatusAsync(scope, context.RequestAborted)));
        endpoints.MapPost(prefix + "/import", (HttpContext context, string scope, VisitorProviderAdministration providers) => ControllerEndpoints.AdminAsync(context,
            DashboardPermission.CredentialManagement, async () => await providers.ImportAsync(scope, (await ControllerEndpoints.BodyAsync<VisitorProviderActivation>(context)).ExpectedRevision,
                DashboardPermissionService.Actor(context), context.RequestAborted)));
        endpoints.MapPut(prefix, (HttpContext context, string scope, VisitorProviderAdministration providers) => ControllerEndpoints.AdminAsync(context,
            DashboardPermission.CredentialManagement, async () => await providers.SaveDraftAsync(scope, await ControllerEndpoints.BodyAsync<VisitorProviderEdit>(context),
                DashboardPermissionService.Actor(context), context.RequestAborted)));
        endpoints.MapPost(prefix + "/validate", (HttpContext context, string scope, VisitorProviderAdministration providers) => ControllerEndpoints.AdminAsync(context,
            DashboardPermission.CredentialManagement, async () =>
{
    await providers.ValidateAsync(scope, await ControllerEndpoints.BodyAsync<VisitorProviderEdit>(context), context.RequestAborted);
    return new { valid = true };
}));
        endpoints.MapPost(prefix + "/activate", (HttpContext context, string scope, VisitorProviderAdministration providers) => ControllerEndpoints.AdminAsync(context,
            DashboardPermission.CredentialManagement, async () => await providers.ActivateAsync(scope, await ControllerEndpoints.BodyAsync<VisitorProviderActivation>(context),
                DashboardPermissionService.Actor(context), context.RequestAborted)));
        return endpoints;
    }
}
