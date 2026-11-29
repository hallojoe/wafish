using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Infrastructure.Auth;
using Wafish.Runtime.Management;
using Wafish.Services;

namespace Wafish.Administration.Management;

/// <summary>
/// Maps operator snapshot requests and authenticated gateway result uploads.
/// </summary>
internal static class InspectionEndpoints
{
    /// <summary>
    /// Registers the inspection routes beside the existing fleet routes.
    /// </summary>
    /// <param name="endpoints">The controller's endpoint builder.</param>
    /// <param name="prefix">The configured fleet API prefix.</param>
    internal static void Map(IEndpointRouteBuilder endpoints, string prefix)
    {
        endpoints.MapPost(prefix + "/{gateway}/inspections", (HttpContext context, string gateway, ControllerService controller, ControllerInspections inspections) =>
            OperatorAsync(context, gateway, controller, inspections, null));
        endpoints.MapGet(prefix + "/{gateway}/inspections/{id:guid}", (HttpContext context, string gateway, Guid id, ControllerService controller, ControllerInspections inspections) =>
            OperatorAsync(context, gateway, controller, inspections, id));
        endpoints.MapPost("/_wafish/management/v1/gateways/{gateway}/inspections/{id:guid}", AcceptAsync);
    }

    /// <summary>
    /// Binds each request and result to the enrolled gateway and the signed-in operator.
    /// </summary>
    /// <param name="context">The operator request.</param>
    /// <param name="gateway">The enrolled gateway identifier.</param>
    /// <param name="controller">The controller enrollment service.</param>
    /// <param name="inspections">The bounded request store.</param>
    /// <param name="id">The result identifier, or null to request a snapshot.</param>
    private static Task<IResult> OperatorAsync(HttpContext context, string gateway, ControllerService controller, ControllerInspections inspections, Guid? id)
        => ControllerEndpoints.AdminAsync(context, DashboardPermission.Read, async () =>
        {
            var state = await controller.ReadAsync(context.RequestAborted);
            var enrollment = state.Gateways.FirstOrDefault(g => g.Id == gateway && !g.Revoked);
            if (enrollment == null)
            {
                return new { status = "unavailable" };
            }
            var owner = DashboardUserIdentity.Owner(context);
            var auth = context.RequestServices.GetRequiredService<IOptions<DashboardOptions>>().Value.Auth;
            if (owner == null && auth.AuthMode == DashboardAuthMode.ApiKey && auth.AuthorizeRequest == null)
            {
                owner = "controller-api-key";
            }
            if (owner == null)
            {
                return new { status = "operator-identity-required" };
            }
            if (id.HasValue)
            {
                return inspections.Read(gateway, owner, id.Value);
            }
            if (!context.Request.HasJsonContentType())
            {
                throw new InvalidDataException("JSON required.");
            }
            var result = inspections.Start(enrollment, owner);
            context.RequestServices.GetRequiredService<IConfigChangeAuditLog>().RecordSuccess("GatewayInspectionRequested", gateway,
                DashboardPermissionService.Actor(context));
            return result;
        });

    /// <summary>
    /// Accepts a bounded inspection result after checking the client's enrollment certificate.
    /// </summary>
    /// <param name="context">The gateway request.</param>
    /// <param name="gateway">The enrolled gateway identifier.</param>
    /// <param name="id">The inspection request identifier.</param>
    /// <param name="controller">The enrollment service.</param>
    /// <param name="inspections">The bounded result store.</param>
    private static async Task<IResult> AcceptAsync(HttpContext context, string gateway, Guid id, ControllerService controller, ControllerInspections inspections)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps || context.Request.Headers.ContainsKey("Origin"))
        {
            return Results.StatusCode(403);
        }
        var certificate = await context.Connection.GetClientCertificateAsync(context.RequestAborted);
        if (certificate == null)
        {
            return Results.StatusCode(401);
        }
        try
        {
            controller.Authenticate(await controller.ReadAsync(context.RequestAborted), gateway, certificate);
            var result = await ControllerEndpoints.BodyAsync<GatewayInspection>(context, 128 * 1024);
            if (result.Routes is not { Length: <= 100 } || result.Clusters is not { Length: <= 100 } ||
                result.Plugins is not { Length: <= 100 } || result.RecentLogs is { Length: > 25 })
            {
                return Results.BadRequest();
            }
            return inspections.Complete(gateway, id, result) ? Results.NoContent() : Results.NotFound();
        }
        catch (GatewayNotEnrolledException)
        {
            return Results.StatusCode(403);
        }
        catch (Exception error) when (error is ArgumentException or JsonException or InvalidDataException)
        {
            return Results.BadRequest();
        }
    }
}
