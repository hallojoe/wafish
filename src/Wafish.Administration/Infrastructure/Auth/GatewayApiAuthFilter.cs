using System.Text;
using Wafish.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace Wafish.Dashboard.Infrastructure.Auth;

/// <summary>
/// Authorization filter for GatewayConfigController. Supports BasicAuth and ApiKey modes.
/// </summary>
internal sealed class GatewayApiAuthFilter : IAsyncAuthorizationFilter
{
    private readonly GatewayApiAuthOptions _opts;

    /// <summary>
    /// Creates an instance of <see cref="GatewayApiAuthFilter"/> with the supplied inputs.
    /// </summary>
    /// <param name="options">The options that supply settings for gateway API auth filter.</param>
    public GatewayApiAuthFilter(IOptions<GatewayApiAuthOptions> options) => _opts = options.Value;

    /// <summary>
    /// Handles on authorization.
    /// </summary>
    /// <param name="ctx">The ctx used for gateway API auth filter.</param>
    public Task OnAuthorizationAsync(AuthorizationFilterContext ctx)
    {
        var req = ctx.HttpContext.Request;
        var ok = Services.ControlPlaneCredentials.Validate(req.Headers, _opts);

        if (!ok)
        {
            ctx.Result = new JsonResult(new { code = 401, message = "Unauthorized" }) { StatusCode = 401 };
        }

        return Task.CompletedTask;
    }
}
