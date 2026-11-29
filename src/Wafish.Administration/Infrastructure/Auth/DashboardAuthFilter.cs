using Wafish.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Wafish.Dashboard.Infrastructure.Auth;

/// <summary>
/// Async auth filter for Dashboard controllers.
/// Applies to administration and built-in plugin controllers.
/// Skips authentication entry actions. Returns HTTP 401 for unauthorized API calls.
/// Uses IDashboardAuthorizationService for unified authorization check.
/// </summary>
internal sealed class DashboardAuthFilter : IAsyncAuthorizationFilter
{
    private readonly IDashboardAuthorizationService _authService;

    /// <summary>
    /// Creates an instance of <see cref="DashboardAuthFilter"/> with the supplied inputs.
    /// </summary>
    /// <param name="authService">The auth service used for dashboard auth filter.</param>
    public DashboardAuthFilter(IDashboardAuthorizationService authService)
    {
        _authService = authService;
    }

    /// <inheritdoc/>
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (context.ActionDescriptor is not ControllerActionDescriptor { ControllerTypeInfo: var ci })
        {
            return;
        }

        if (!DashboardRouteConvention.IsAdministrationController(ci))
        {
            return;
        }

        var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<DashboardOptions>>().Value;
        var policy = context.HttpContext.RequestServices.GetRequiredService<ControlPlaneAccessPolicy>();
        if (!policy.IsAllowed(context.HttpContext, options.Auth.AuthMode == DashboardAuthMode.None && options.Auth.AuthorizeRequest == null))
        {
            context.Result = new JsonResult(new { code = 403, message = "Administration requires HTTPS or an allowed direct loopback connection." }) { StatusCode = 403 };
            return;
        }

        // Public authentication entry actions still require the control-plane access policy.
        var actionName = ((ControllerActionDescriptor)context.ActionDescriptor).ActionName;
        if ((ci == typeof(Modules.Dashboard.Controllers.DashboardAuthController) && actionName is "Login" or "Logout")
            || (ci == typeof(Modules.Dashboard.Controllers.DashboardWebAuthnController) && actionName is "BeginLogin" or "CompleteLogin"))
        {
            return;
        }

        // Use authorization service for unified check
        if (await _authService.IsAuthorizedAsync(context.HttpContext))
        {
            var action = (ControllerActionDescriptor)context.ActionDescriptor;
            var permissions = context.HttpContext.RequestServices.GetRequiredService<IDashboardPermissionService>();
            if (!await permissions.IsAllowedAsync(context.HttpContext, DashboardPermissionService.Required(action, context.HttpContext.Request.Method),
                action.ControllerName + "." + action.ActionName, context.HttpContext.RequestAborted))
            {
                context.Result = new JsonResult(new { code = 403, message = "Operation permission denied." }) { StatusCode = 403 };
            }

            return;
        }

        if (context.HttpContext.Response.StatusCode == 429)
        {
            context.Result = new JsonResult(new { code = 429, message = "Too many authentication attempts. Retry later." }) { StatusCode = 429 };
            return;
        }
        if (options.Auth.AuthMode == DashboardAuthMode.BasicAuth)
        {
            context.HttpContext.Response.Headers.WWWAuthenticate = "Basic realm=\"Gateway administration\", charset=\"UTF-8\"";
            context.Result = new UnauthorizedResult();
        }
        else
        {
            context.Result = new JsonResult(new { code = 401, message = "Unauthorized" }) { StatusCode = 401 };
        }
    }
}
