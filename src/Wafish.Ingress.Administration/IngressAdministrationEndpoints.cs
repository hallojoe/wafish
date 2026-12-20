using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Infrastructure.Auth;
using Wafish.Dashboard.Infrastructure.Deployment;
using Wafish.Ingress.Adapter;
using Wafish.Services;

namespace Wafish.Ingress.Administration;

/// <summary>Explicitly maps the experimental native ingress management endpoints.</summary>
public static class IngressAdministrationEndpoints
{
    /// <summary>Maps authenticated preview, status and revision-bound synchronization.</summary>
    /// <remarks>Map only on the administration pipeline of an explicitly configured split host.</remarks>
    public static IEndpointRouteBuilder MapWafishIngressAdministration(this IEndpointRouteBuilder endpoints)
    {
        var service = endpoints.ServiceProvider.GetRequiredService<GatewayIngressSynchronizer>();
        var options = endpoints.ServiceProvider.GetRequiredService<IOptions<DashboardOptions>>();
        if (options.Value.Auth.AuthMode == DashboardAuthMode.None)
        {
            throw new InvalidOperationException("Native ingress administration requires authentication.");
        }

        var prefix = "/" + options.Value.RoutePrefix.Trim('/') + "/api/ingress";
        endpoints.MapGet(prefix + "/status", (Delegate)(Task<IResult> (HttpContext context) => ExecuteAsync(context, false, () =>
        {
            var status = service.Status;
            return Task.FromResult<IResult>(Results.Json(new
            {
                provider = service.Provider,
                status.DesiredRevision,
                status.LastObservedRevision,
                status.Phase,
                phaseName = status.Phase.ToString(),
                status.UpdatedAt,
                managesApplications = service.ManagesApplications
            }));
        }))).WithName("Wafish.Ingress.Status");
        endpoints.MapGet(prefix + "/preview", (Delegate)(Task<IResult> (HttpContext context) => ExecuteAsync(context, false, () =>
        {
            var preview = service.PreviewSelection();
            return Task.FromResult<IResult>(Results.Json(new
            {
                preview.Configuration.Revision,
                preview.Configuration.Routes,
                preview.SelectionRevision
            }));
        })));
        if (service.ManagesApplications)
        {
            endpoints.MapGet(prefix + "/applications", (Delegate)(Task<IResult> (HttpContext context) => ExecuteAsync(context, false, () =>
                Task.FromResult<IResult>(Results.Json(service.GetApplications())))));
            endpoints.MapPut(prefix + "/applications", (HttpContext context, NativeApplicationSelectionRequest request) =>
                ExecuteAsync(context, true, async () =>
                {
                    var audit = context.RequestServices.GetRequiredService<IConfigChangeAuditLog>();
                    var actor = DashboardPermissionService.Actor(context);
                    try
                    {
                        var saved = await service.SaveApplicationsAsync(request.ExpectedRevision, request.EnabledIds, context.RequestAborted);
                        audit.RecordSuccess("IngressApplicationSelection", service.Provider, actor, after: saved.EnabledIds);
                        return Results.Json(saved);
                    }
                    catch (NativeApplicationSelectionConflictException)
                    {
                        audit.RecordFailure("IngressApplicationSelection", service.Provider, "Selection conflict.", actor);
                        return Results.Json(new { outcome = "SelectionConflict" }, statusCode: 409);
                    }
                    catch (ArgumentException)
                    {
                        audit.RecordFailure("IngressApplicationSelection", service.Provider, "Invalid application selection.", actor);
                        return Results.Json(new { outcome = "ValidationRejected" }, statusCode: 400);
                    }
                    catch (IOException)
                    {
                        audit.RecordFailure("IngressApplicationSelection", service.Provider, "Selection persistence failed.", actor);
                        return Results.Json(new { outcome = "StorageFailure" }, statusCode: 503);
                    }
                }));
        }
        endpoints.MapPost(prefix + "/synchronize/{revision:long}", (HttpContext context, long revision, long? selectionRevision) =>
            ExecuteAsync(context, true, async () =>
            {
                var audit = context.RequestServices.GetRequiredService<IConfigChangeAuditLog>();
                var actor = DashboardPermissionService.Actor(context);
                try
                {
                    var status = await service.SynchronizeAsync(revision, selectionRevision, context.RequestAborted);
                    if (status.Phase == IngressDeploymentPhase.Observed)
                    {
                        audit.RecordSuccess("IngressSynchronize", revision.ToString(System.Globalization.CultureInfo.InvariantCulture), actor);
                        return Results.Json(status);
                    }
                    audit.RecordFailure("IngressSynchronize", revision.ToString(System.Globalization.CultureInfo.InvariantCulture), "Provider configuration was not observed.", actor);
                    return Results.Json(status, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
                catch (NativeApplicationSelectionConflictException)
                {
                    audit.RecordFailure("IngressSynchronize", revision.ToString(System.Globalization.CultureInfo.InvariantCulture), "Application selection changed.", actor);
                    return Results.Json(new { status = service.Status, outcome = "SelectionConflict" }, statusCode: 409);
                }
                catch (IngressSnapshotConflictException)
                {
                    audit.RecordFailure("IngressSynchronize", revision.ToString(System.Globalization.CultureInfo.InvariantCulture), "Active snapshot changed; inspect provider status before retrying.", actor);
                    return Results.Json(new { status = service.Status, outcome = "SnapshotConflict" }, statusCode: StatusCodes.Status409Conflict);
                }
                catch (Exception) when (!context.RequestAborted.IsCancellationRequested)
                {
                    audit.RecordFailure("IngressSynchronize", revision.ToString(System.Globalization.CultureInfo.InvariantCulture), "Deployment not verified.", actor);
                    return Results.Json(new { status = service.Status, outcome = "DeploymentUnverified" }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            }));
        return endpoints;
    }

    private static async Task<IResult> ExecuteAsync(HttpContext context, bool mutation, Func<Task<IResult>> operation)
    {
        context.Response.Headers.CacheControl = "no-store";
        var services = context.RequestServices;
        var dashboard = services.GetRequiredService<IOptions<DashboardOptions>>().Value;
        if (dashboard.Auth.AuthMode == DashboardAuthMode.None ||
            !await services.GetRequiredService<IDashboardAuthorizationService>().IsAuthorizedAsync(context))
        {
            return Results.StatusCode(context.Response.StatusCode == 429 ? 429 : 401);
        }

        var permissions = services.GetRequiredService<IDashboardPermissionService>();
        var permission = mutation ? DashboardPermission.ConfigurationWrite : DashboardPermission.Read;
        if (!await permissions.IsAllowedAsync(context, permission, "Ingress" + context.Request.Path, context.RequestAborted) ||
            mutation && !await permissions.IsAllowedAsync(context, DashboardPermission.CredentialManagement, "Ingress.Synchronize", context.RequestAborted))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (mutation && context.Request.Headers.Origin.Count > 0 &&
            (context.Request.Headers.Origin.Count != 1 || context.Request.Headers.Origin[0] != context.Request.Scheme + "://" + context.Request.Host))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        // Restrict the first administration integration to a distinct loopback proxy listener.
        // Never allow an operator request to supply an origin or management API address.
        var deployment = services.GetService<IOptions<DeploymentOptions>>()?.Value;
        var origin = services.GetRequiredService<GatewayIngressSynchronizer>().ProxyOrigin;
        if (!HasDedicatedLoopbackProxy(deployment, origin, context.Connection.LocalPort))
        {
            return Results.Json(new { outcome = "DedicatedProxyListenerRequired" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        try
        {
            return await operation();
        }
        catch (InvalidOperationException)
        {
            return Results.Json(new { outcome = "IngressUnavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>Validates the deliberately narrow supported listener topology.</summary>
    public static bool HasDedicatedLoopbackProxy(DeploymentOptions? deployment, Uri origin, int administrationPort)
    {
        return deployment is { Mode: DeploymentMode.Split, AutoUseMiddleware: true } &&
            origin.IsAbsoluteUri && origin.Scheme == Uri.UriSchemeHttp && origin.Host == "127.0.0.1" &&
            origin.Port != administrationPort &&
            deployment.ResolvedEndpoints.Any(endpoint => endpoint.Port == administrationPort &&
                (endpoint.Role.Equals("Admin", StringComparison.OrdinalIgnoreCase) || endpoint.Role.Equals("Dashboard", StringComparison.OrdinalIgnoreCase))) &&
            deployment.ResolvedEndpoints.Count(endpoint => endpoint.Port == origin.Port) == 1 &&
            deployment.ResolvedEndpoints.Any(endpoint => endpoint.Port == origin.Port && endpoint.IpAddress == "127.0.0.1" &&
                endpoint.Role.Equals("Proxy", StringComparison.OrdinalIgnoreCase));
    }
}

public sealed record NativeApplicationSelectionRequest(long ExpectedRevision, string[] EnabledIds);
