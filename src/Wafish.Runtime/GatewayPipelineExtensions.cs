using Wafish.Plugin.ExternalLogin;
using Wafish.Plugin.ClaimsTransform;
using Wafish.Dashboard.Infrastructure.Plugin;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Wafish.Dashboard.Infrastructure.Deployment;
using Wafish.Dashboard.Infrastructure.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Wafish.Runtime;

/// <summary>
/// Controls gateway middleware independently of administration presentation.
/// </summary>
public class GatewayPipelineOptions
{
    public bool? AutoUseMiddleware { get; set; }
    public bool UseDeploymentMiddleware { get; set; } = true;
    public bool UseBuiltInProxyPipeline { get; set; } = true;
    public bool AutoUseCors { get; set; } = true;
    public bool AutoUseAuthorization { get; set; } = true;
}

/// <summary>
/// Provides extension methods to configure gateway pipeline in the host.
/// </summary>
public static class GatewayPipelineExtensions
{
    private const string ConfiguredKey = "__WafishGateway_Configured";

    /// <summary>
    /// Composes gateway middleware. The optional administration callback adds presentation at its existing pipeline position.
    /// </summary>
    /// <param name="app">The application pipeline builder that receives middleware.</param>
    /// <param name="options">The optional options for this operation.</param>
    /// <param name="configureAdministration">The optional configure administration for this operation.</param>
    /// <param name="configureProxy">The optional configure proxy for this operation.</param>
    public static IApplicationBuilder UseWafishGateway(this IApplicationBuilder app,
        GatewayPipelineOptions? options = null,
        Action<IApplicationBuilder>? configureAdministration = null,
        Action<IReverseProxyApplicationBuilder>? configureProxy = null)
    {
        if (app.Properties.ContainsKey(ConfiguredKey))
        {
            return app;
        }

        app.Properties[ConfiguredKey] = true;
        options ??= new();
        var deployment = app.ApplicationServices.GetRequiredService<IOptions<DeploymentOptions>>().Value;
        // Resolve endpoint roles before using the normalized deployment mode.
        var resolver = app.ApplicationServices.GetService<EndpointRoleResolver>();
        var auto = options.AutoUseMiddleware ?? deployment.AutoUseMiddleware;
        if (!options.AutoUseAuthorization || !options.UseBuiltInProxyPipeline)
        {
            app.ApplicationServices.GetRequiredService<Services.RoutePolicyPipelineSupport>().DisablePrincipalTransformation();
        }

        app.Use((context, next) => context.RequestServices.GetRequiredService<PluginRuntimeDomainManager>()
            .InvokePrincipalPipelineAsync(context, next));
        if (app.ApplicationServices.GetService<ExternalLoginCatalog>() != null)
        {
            if (!options.AutoUseAuthorization || !options.UseBuiltInProxyPipeline)
            {
                throw new InvalidOperationException("External login requires the built-in authentication and authorization pipeline.");
            }

            app.Use((context, next) => context.RequestServices.GetRequiredService<ExternalLoginRuntime>().InvokeAsync(context, next));
            app.UseAuthentication();
            app.Use((context, next) => context.RequestServices.GetRequiredService<ExternalLoginRuntime>().AuthorizeAsync(context, next));
        }
        if (options.AutoUseCors)
        {
            app.UseCors();
        }

        app.Use(async (context, next) =>
        {
            if (PrincipalClaimTransformer.RequiresTransformation(context))
            {
                // Authentication middleware remains host-owned outside visitor login. Resolve a default scheme when needed.
                if (!context.User.Identities.Any(i => i.IsAuthenticated))
                {
                    var schemes = context.RequestServices.GetService<IAuthenticationSchemeProvider>();
                    if (schemes != null && await schemes.GetDefaultAuthenticateSchemeAsync() is { } scheme)
                    {
                        var result = await context.AuthenticateAsync(scheme.Name);
                        if (result.Succeeded)
                        {
                            context.User = result.Principal!;
                        }
                    }
                }

                // Native policies transform through the policy evaluator after their authentication step.
                var policyProvider = context.RequestServices.GetRequiredService<Microsoft.AspNetCore.Authorization.IAuthorizationPolicyProvider>();
                var endpoint = context.GetEndpoint()!;
                var policy = await Microsoft.AspNetCore.Authorization.AuthorizationPolicy.CombineAsync(policyProvider,
                    endpoint.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>(),
                    endpoint.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.AuthorizationPolicy>());
                if (policy == null)
                {
                    var error = context.RequestServices.GetRequiredService<IGatewayPrincipalTransformer>().Transform(context);
                    if (error != null)
                    {
                        var schemes = context.RequestServices.GetService<IAuthenticationSchemeProvider>();
                        if (error == 401 && schemes != null && await schemes.GetDefaultChallengeSchemeAsync() != null)
                        {
                            await context.ChallengeAsync();
                        }
                        else
                        {
                            context.Response.StatusCode = error.Value;
                        }

                        return;
                    }
                }
            }
            await next(context);
        });

        if (options.AutoUseAuthorization)
        {
            app.UseAuthorization();
        }

        if (auto && options.UseDeploymentMiddleware)
        {
            if (resolver != null && deployment.Mode != DeploymentMode.AllInOne)
            {
                app.UseMiddleware<EndpointRouterMiddleware>();
            }

            if (deployment.HealthCheck.Enabled)
            {
                app.UseMiddleware<HealthCheckMiddleware>();
            }
        }

        var middleware = app.ApplicationServices.GetRequiredService<IOptions<Infrastructure.Middleware.GatewayMiddlewareOptions>>().Value;
        var prefixes = middleware.AdditionalAdministrationPrefixes.Append(middleware.RoutePrefix)
            .Select(prefix => "/" + prefix.Trim('/')).ToArray();
        // Proxy compression belongs inside the response-cache boundary.
        // Administration pages and assets can use the framework compression middleware.
        app.UseWhen(context => context.GetEndpoint()?.Metadata.GetMetadata<Yarp.ReverseProxy.Model.RouteModel>() == null &&
            prefixes.Any(prefix => context.Request.Path.StartsWithSegments(prefix)), branch => branch.UseResponseCompression());
        if (deployment.Mode != DeploymentMode.ProxyOnly)
        {
            configureAdministration?.Invoke(app);
        }

        if (auto)
        {
            app.UseWafishRuntime();
        }

        if (deployment.Mode != DeploymentMode.DashboardOnly && app is IEndpointRouteBuilder endpoints)
        {
            endpoints.MapWafishProxy(configureProxy, auto && options.UseBuiltInProxyPipeline);
        }

        return app;
    }
}
