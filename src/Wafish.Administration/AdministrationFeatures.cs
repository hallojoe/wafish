using Wafish.Dashboard.Infrastructure.Alert;
using Wafish.Dashboard.Infrastructure.Notifications;
using Wafish.Dashboard.Modules.Dashboard.Controllers;
using Wafish.Dashboard.Modules.Dashboard.Services;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Wafish.Administration;

/// <summary>
/// Selects which administration modules a host exposes.
/// </summary>
public sealed class AdministrationFeatures
{
    public bool Ai { get; internal set; }
    public bool Mcp { get; internal set; }
}

/// <summary>
/// Filters discovered MVC controllers so the host exposes only enabled administration modules.
/// </summary>
/// <param name="features">The features included in this administration feature convention.</param>
internal sealed class AdministrationFeatureConvention(AdministrationFeatures features) : IApplicationModelConvention
{
    /// <inheritdoc/>
    public void Apply(ApplicationModel application)
    {
        if (!features.Ai)
        {
            foreach (var controller in application.Controllers.Where(c => c.ControllerType.AsType() == typeof(AIController)).ToArray())
            {
                application.Controllers.Remove(controller);
            }
        }
    }
}

/// <summary>
/// Applies the selected administration features when registering MVC endpoints.
/// </summary>
public static class AdministrationFeatureExtensions
{
    /// <summary>
    /// Adds Wafish AI to the current configuration or collection.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    public static IServiceCollection AddWafishAI(this IServiceCollection services)
    {
        var features = GetFeatures(services);
        if (features.Ai)
        {
            return services;
        }

        features.Ai = true;
        services.TryAddSingleton<AIConfigStore>();
        services.TryAddSingleton<AIFunctionService>();
        services.TryAddSingleton<AIService>();
        services.Replace(ServiceDescriptor.Singleton<IGatewayAlertService>(sp => new AIEnhancedAlertService(
            sp.GetRequiredService<WebhookAlertService>(), sp.GetRequiredService<AIConfigStore>(), sp,
            sp.GetRequiredService<ILogger<AIEnhancedAlertService>>())));
        return services;
    }

    /// <summary>
    /// Adds Wafish MCP to the current configuration or collection.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    public static IServiceCollection AddWafishMcp(this IServiceCollection services)
    {
        var features = GetFeatures(services);
        if (features.Mcp)
        {
            return services;
        }

        features.Mcp = true;
        services.TryAddSingleton<AIConfigStore>();
        services.TryAddSingleton<AIFunctionService>();
        services.AddHostedService<McpServerHost>();
        return services;
    }

    /// <summary>
    /// Returns features for the current operation.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    private static AdministrationFeatures GetFeatures(IServiceCollection services)
    {
        services.AddWafishAdministration();
        return (AdministrationFeatures)services.Single(d => d.ServiceType == typeof(AdministrationFeatures)).ImplementationInstance!;
    }
}
