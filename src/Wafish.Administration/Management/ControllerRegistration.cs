using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Wafish.Administration.Management;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Infrastructure.Auth;
using Wafish.Dashboard.Modules.Dashboard.Controllers;
using Wafish.Dashboard.Modules.GatewayConfig.Services;
using Wafish.Services;

namespace Wafish.Administration;

public static partial class AdministrationServiceCollectionExtensions
{
    /// <summary>
    /// Register a controller without YARP, proxy endpoints, or local gateway background services.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    /// <param name="configure">The optional configure for this operation.</param>
    public static IServiceCollection AddWafishController(this IServiceCollection services, Action<DashboardOptions>? configure = null)
    {
        if (services.Any(s => s.ServiceType == typeof(AdministrationMarker) || s.ServiceType == typeof(WafishProxyConfigProvider)))
        {
            throw new InvalidOperationException("Controller registration requires a dedicated process.");
        }

        services.AddSingleton<AdministrationMarker>();
        services.AddSingleton<Management.MediaSourceAdministration>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ControllerService>();
        services.AddSingleton<ControllerInspections>();
        services.AddSingleton<Wafish.Runtime.Management.ControllerProcessRole>();
        services.AddDashboardOptions(configure);
        services.AddDashboardWebInfrastructure();
        services.AddDashboardSecurity();
        services.AddHostedService<AdministrationSecurityValidator>();
        services.TryAddSingleton<IConfigChangeAuditLog, ConfigChangeAuditLog>();
        services.Configure<MvcOptions>(options => options.Conventions.Add(new ControllerOnlyConvention()));
        return services;
    }

    /// <summary>
    /// Limits MVC discovery to the controllers selected for the control plane.
    /// </summary>
    private sealed class ControllerOnlyConvention : IApplicationModelConvention
    {
        /// <inheritdoc/>
        public void Apply(ApplicationModel application)
        {
            foreach (var controller in application.Controllers.Where(c => c.ControllerType.AsType() != typeof(DashboardAuthController) &&
                c.ControllerType.AsType() != typeof(DashboardWebAuthnController)).ToArray())
            {
                application.Controllers.Remove(controller);
            }
        }
    }
}
