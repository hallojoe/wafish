using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wafish.Dashboard.Infrastructure.HostedServices;

namespace Wafish.Dashboard.Infrastructure.HostedServices;

/// <summary>
/// Extension methods for registering background (non-blocking) hosted services.
/// </summary>
internal static class BackgroundHostedServiceExtensions
{
    /// <summary>
    /// Registers a hosted service that runs its StartAsync in a background task,
    /// so it does not block Kestrel from binding ports.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    public static IServiceCollection AddBackgroundHostedService<TService>(this IServiceCollection services)
        where TService : class, IHostedService
    {
        services.AddSingleton<TService>();
        services.AddHostedService(sp => new BackgroundHostedServiceWrapper(
            sp.GetRequiredService<TService>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<BackgroundHostedServiceWrapper>>()));
        return services;
    }
}
