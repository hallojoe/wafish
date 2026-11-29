using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Model;

namespace Wafish.Plugin.RouteAuthorization;

/// <summary>
/// Applies the route authorization policy while processing gateway requests.
/// </summary>
public static class RouteAuthorizationMiddleware
{
    private static readonly ConditionalWeakTable<RouteConfig, AuthorizationPolicy> Policies = new();
    private static readonly Meter Meter = new("Wafish.RouteAuthorization");
    private static readonly Counter<long> Decisions = Meter.CreateCounter<long>("wafish.route_authorization.decisions");

    /// <summary>
    /// Applies route authorization rules to the current request and continues the pipeline when allowed.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    public static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var route = context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?.Config;
        if (route?.Metadata?.ContainsKey(RouteAuthorizationCompiler.MetadataKey) != true)
        {
            await next(context);
            return;
        }

        var policy = Prepare(route);
        var result = await context.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(context.User, context, policy);
        Decisions.Add(1, new KeyValuePair<string, object?>("outcome", result.Succeeded ? "allowed" : "denied"));
        if (result.Succeeded)
        {
            await next(context);
            return;
        }
        await RejectAsync(context);
    }

    /// <summary>
    /// Prepares route authorization for the next stage.
    /// </summary>
    /// <param name="route">The YARP route configuration used for this operation.</param>
    internal static AuthorizationPolicy Prepare(RouteConfig route) => Policies.GetValue(route, r =>
        {
            var compiled = RouteAuthorizationCompiler.Compile(JsonSerializer.Deserialize<RouteAuthorizationOptions>(r.Metadata![RouteAuthorizationCompiler.MetadataKey], RouteAuthorizationCompiler.Json)!);
            return new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireAssertion(c => compiled.Allows(c.User)).Build();
        });

    /// <summary>
    /// Rejects the supplied route authorization.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    private static async Task RejectAsync(HttpContext context)
    {
        if (context.Features.Get<Plugins.GatewayVisitorIdentityFeature>() != null)
        {
            context.Response.StatusCode = 403;
            return;
        }

        var schemes = context.RequestServices.GetService<IAuthenticationSchemeProvider>();
        if (context.User.Identities.Any(i => i.IsAuthenticated))
        {
            if (schemes != null && await schemes.GetDefaultForbidSchemeAsync() != null)
            {
                await context.ForbidAsync();
            }
            else
            {
                context.Response.StatusCode = 403;
            }
        }
        else
        {
            if (schemes != null && await schemes.GetDefaultChallengeSchemeAsync() != null)
            {
                await context.ChallengeAsync();
            }
            else
            {
                context.Response.StatusCode = 401;
            }
        }
    }
}
