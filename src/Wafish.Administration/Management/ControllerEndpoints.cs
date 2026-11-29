using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Infrastructure.Auth;
using Wafish.Runtime.Management;
using Wafish.Storage;

namespace Wafish.Administration.Management;

/// <summary>
/// Maps the control plane routes used to enroll gateways and publish configuration.
/// </summary>
public static class ControllerEndpoints
{
    /// <summary>
    /// Maps Wafish controller to the form expected by the caller.
    /// </summary>
    /// <param name="endpoints">The route builder that receives the endpoint mappings.</param>
    public static IEndpointRouteBuilder MapWafishController(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllers();
        ConsoleEndpoints.Map(endpoints);
        MediaSourceEndpoints.Map(endpoints);
        endpoints.MapWafishVisitorProviders();
        var prefix = "/" + endpoints.ServiceProvider.GetRequiredService<IOptions<DashboardOptions>>().Value.RoutePrefix.Trim('/') + "/api/fleet";
        InspectionEndpoints.Map(endpoints, prefix);
        endpoints.MapGet(prefix, (HttpContext context, ControllerService controller) => AdminAsync(context, DashboardPermission.Read,
            async () => await controller.ReadAsync(context.RequestAborted)));
        endpoints.MapGet(prefix + "/status", (HttpContext context, ControllerService controller, TimeProvider clock) => AdminAsync(context, DashboardPermission.Read,
            async () =>
            {
                var state = await controller.ReadAsync(context.RequestAborted);
                return new
                {
                    state.Revision,
                    gateways = state.Gateways.Select(g => new
                    {
                        g.Id,
                        g.Group,
                        g.Revoked,
                        g.Desired,
                        g.Downloaded,
                        g.Active,
                        g.Seen,
                        g.Outcome,
                        connected = g.Seen > clock.GetUtcNow().AddMinutes(-15),
                        pending = g.Desired != g.Active
                    }),
                    groups = state.Groups.Select(g => new { g.Id, g.Revision, partial = state.Gateways.Any(n => n.Group == g.Id && !n.Revoked && n.Active != g.Revision) })
                };
            }));
        endpoints.MapGet(prefix + "/audit", (HttpContext context, IControllerRepository repository) => AdminAsync(context, DashboardPermission.Read,
            async () => await repository.AuditAsync(context.RequestAborted)));
        endpoints.MapPost(prefix + "/enroll", (HttpContext context, ControllerService controller) => AdminAsync(context, DashboardPermission.CredentialManagement,
            async () => await controller.EnrollAsync(await BodyAsync<ControllerEnrollment>(context), DashboardPermissionService.Actor(context), context.RequestAborted)));
        endpoints.MapPost(prefix + "/publish", (HttpContext context, ControllerService controller) => AdminAsync(context, DashboardPermission.ConfigurationWrite,
            async () => await controller.PublishConfigurationAsync(await BodyAsync<ControllerPublish>(context), DashboardPermissionService.Actor(context), context.RequestAborted)));
        endpoints.MapPost(prefix + "/rollout", (HttpContext context, ControllerService controller) => AdminAsync(context, DashboardPermission.ConfigurationWrite,
            async () => await controller.RolloutAsync(await BodyAsync<ControllerRollout>(context), DashboardPermissionService.Actor(context), context.RequestAborted)));
        endpoints.MapPost("/_wafish/management/v1/gateways/{id}/accounts/resolve", async (HttpContext context, string id, ControllerService controller) =>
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
                var state = await controller.ReadAsync(context.RequestAborted);
                var gateway = controller.Authenticate(state, id, certificate);
                var identity = await BodyAsync<VisitorIdentity>(context);
                VisitorIdentityRules.Validate(identity);
                var configuration = state.Groups.SingleOrDefault(g => g.Id == gateway.Group)?.Revisions.SingleOrDefault(r => r.Revision == gateway.Desired)?.Configuration;
                if (configuration?.VisitorSites?.Contains(identity.Site, StringComparer.Ordinal) != true)
                {
                    return Results.StatusCode(403);
                }

                var accounts = context.RequestServices.GetService<IVisitorAccountRepository>();
                if (accounts == null)
                {
                    return Results.StatusCode(503);
                }

                return Results.Json(await accounts.ResolveAsync(identity, context.RequestAborted), ManagedConfigurationRules.Json);
            }
            catch (GatewayNotEnrolledException)
            {
                return Results.StatusCode(403);
            }
            catch (Exception error) when (error is ArgumentException or JsonException or InvalidDataException)
            {
                return Results.StatusCode(400);
            }
        });

        foreach (var operation in new[] { "read", "change" })
        {
            endpoints.MapPost("/_wafish/management/v1/gateways/{id}/accounts/" + operation, (HttpContext context, string id, ControllerService controller) =>
                VisitorAccountRequestAsync(context, id, controller, operation));
        }

        endpoints.MapGet("/_wafish/management/v1/gateways/{id}/state", async (HttpContext context, string id, ControllerService controller) =>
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
                var gateway = controller.Authenticate(await controller.ReadAsync(context.RequestAborted), id, certificate);
                return Results.Json(new GatewayPoll(1, gateway.Desired, null, gateway.Observation), ManagedConfigurationRules.Json);
            }
            catch (GatewayNotEnrolledException)
            {
                return Results.StatusCode(403);
            }
        });
        endpoints.MapPost("/_wafish/management/v1/gateways/{id}/poll", async (HttpContext context, string id, ControllerService controller) =>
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
                // Require enrollment before reading attacker-controlled bodies. TLS must validate the certificate chain.
                controller.Authenticate(await controller.ReadAsync(context.RequestAborted), id, certificate);
                var poll = await controller.PollAsync(id, certificate, await BodyAsync<GatewayReport>(context), context.RequestAborted);
                var request = context.RequestServices.GetRequiredService<ControllerInspections>().Poll(id, context.Request.Headers["Wafish-Inspection-Version"] == "1");
                if (request.HasValue)
                {
                    context.Response.Headers["Wafish-Inspection-Request"] = request.Value.ToString("D");
                }
                return Results.Json(poll, ManagedConfigurationRules.Json);
            }
            catch (GatewayNotEnrolledException)
            {
                return Results.StatusCode(403);
            }
            catch (ControllerConflictException)
            {
                return Results.StatusCode(409);
            }
            catch (Exception error) when (error is ArgumentException or JsonException or InvalidDataException)
            {
                return Results.StatusCode(400);
            }
        });
        return endpoints;
    }

    /// <summary>
    /// Handles visitor account request.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="id">The ID used for controller endpoints.</param>
    /// <param name="controller">The controller used for controller endpoints.</param>
    /// <param name="operation">The operation used for controller endpoints.</param>
    private static async Task<IResult> VisitorAccountRequestAsync(HttpContext context, string id, ControllerService controller, string operation)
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
            var state = await controller.ReadAsync(context.RequestAborted);
            var gateway = controller.Authenticate(state, id, certificate);
            var mutation = operation == "change" ? await BodyAsync<VisitorAccountMutation>(context) : null;
            var lookup = mutation == null ? await BodyAsync<VisitorAccountLookup>(context) : new(mutation.Site, mutation.Account);
            if (!VisitorIdentityRules.Origin(lookup.Site) || !VisitorIdentityRules.AccountId(lookup.Account))
            {
                return Results.StatusCode(400);
            }

            var configuration = state.Groups.SingleOrDefault(g => g.Id == gateway.Group)?.Revisions.SingleOrDefault(r => r.Revision == gateway.Desired)?.Configuration;
            if (configuration?.VisitorSites?.Contains(lookup.Site, StringComparer.Ordinal) != true)
            {
                return Results.StatusCode(403);
            }

            var accounts = context.RequestServices.GetService<IVisitorAccountLinkRepository>();
            if (accounts == null)
            {
                return Results.StatusCode(503);
            }

            if (mutation != null)
            {
                return Results.Json(await accounts.ApplyAsync(mutation, context.RequestAborted), ManagedConfigurationRules.Json);
            }

            var account = await accounts.ReadAsync(lookup.Site, lookup.Account, context.RequestAborted);
            return account == null ? Results.NotFound() : Results.Json(account, ManagedConfigurationRules.Json);
        }
        catch (GatewayNotEnrolledException)
        {
            return Results.StatusCode(403);
        }
        catch (Exception error) when (error is ArgumentException or JsonException or InvalidDataException)
        {
            return Results.StatusCode(400);
        }
    }

    /// <summary>
    /// Handles admin controller endpoints.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="permission">The permission used for controller endpoints.</param>
    /// <param name="operation">The operation used for controller endpoints.</param>
    internal static async Task<IResult> AdminAsync(HttpContext context, DashboardPermission permission, Func<Task<object>> operation)
    {
        context.Response.Headers.CacheControl = "no-store";
        var authorization = context.RequestServices.GetRequiredService<IDashboardAuthorizationService>();
        if (!await authorization.IsAuthorizedAsync(context))
        {
            return Results.StatusCode(context.Response.StatusCode == 429 ? 429 : 401);
        }

        if (!await context.RequestServices.GetRequiredService<IDashboardPermissionService>().IsAllowedAsync(context, permission, "Fleet" + context.Request.Path, context.RequestAborted))
        {
            return Results.StatusCode(403);
        }

        if (!HttpMethods.IsGet(context.Request.Method) && context.Request.Headers.Origin.Count > 0 &&
            (context.Request.Headers.Origin.Count != 1 || context.Request.Headers.Origin[0] != context.Request.Scheme + "://" + context.Request.Host))
        {
            return Results.StatusCode(403);
        }

        try
        {
            return Results.Json(await operation(), ManagedConfigurationRules.Json);
        }
        catch (ControllerConflictException)
        {
            return Results.Json(new { status = 409, outcome = "Conflict" }, statusCode: 409);
        }
        catch (Exception error) when (error is ArgumentException or JsonException or InvalidDataException)
        {
            return Results.Json(new { status = 400, outcome = "ValidationRejected" }, statusCode: 400);
        }
    }

    /// <summary>
    /// Handles body controller endpoints.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="maximum">The maximum accepted JSON payload size.</param>
    internal static async Task<T> BodyAsync<T>(HttpContext context, int maximum = ManagedConfigurationRules.MaximumBytes + 4096)
    {
        if (!context.Request.HasJsonContentType())
        {
            throw new InvalidDataException("JSON required.");
        }

        if (context.Request.ContentLength > maximum)
        {
            throw new InvalidDataException("Body exceeds limit.");
        }

        using var buffer = new MemoryStream();
        var bytes = new byte[8192];
        int count;

        while ((count = await context.Request.Body.ReadAsync(bytes, context.RequestAborted)) > 0)
        {
            if (buffer.Length + count > maximum)
            {
                throw new InvalidDataException("Body exceeds limit.");
            }

            buffer.Write(bytes, 0, count);
        }

        return JsonSerializer.Deserialize<T>(buffer.ToArray(), ManagedConfigurationRules.Json) ?? throw new InvalidDataException("Missing body.");
    }
}
