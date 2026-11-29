using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
namespace Wafish.Plugin.ExternalLogin;

/// <summary>
/// Resolves provider options for the active request and falls back to host options.
/// </summary>
/// <param name="fallback">The options that supply settings for visitor provider options monitor.</param>
/// <param name="services">The service provider used to resolve dependencies.</param>
/// <param name="accessor">The accessor included in this visitor provider options monitor.</param>
/// <param name="ownsFallback">The owns fallback included in this visitor provider options monitor.</param>
internal sealed class VisitorProviderOptionsMonitor<T>(IOptionsMonitor<T> fallback, IServiceProvider services, IHttpContextAccessor accessor, bool ownsFallback) : IOptionsMonitor<T>, IDisposable where T : class
{
    public T CurrentValue => Get(Options.DefaultName);

    /// <inheritdoc/>
    public T Get(string? name) => services.GetRequiredService<VisitorProviderManager>().TryOptions<T>(name ?? Options.DefaultName, accessor.HttpContext, out var value) ? value! : fallback.Get(name);

    /// <inheritdoc/>
    public IDisposable? OnChange(Action<T, string?> listener) => fallback.OnChange(listener);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (ownsFallback && fallback is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
/// <summary>
/// Coordinates visitor provider registration operations for the external login plugin.
/// </summary>
internal static class VisitorProviderRegistration
{
    /// <summary>
    /// Adds visitor provider registration to the current configuration or collection.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    /// <param name="configuration">The configuration used for visitor provider registration.</param>
    internal static void Add(IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.TryAddSingleton<IVisitorProviderSource, RepositoryVisitorProviderSource>();
        services.AddSingleton(sp => new VisitorProviderManager(sp, sp.GetRequiredService<ExternalLoginCatalog>(),
            configuration, sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<VisitorAuthenticationProtection>(), sp.GetRequiredService<IVisitorProviderSource>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<VisitorProviderManager>>()));
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<VisitorProviderManager>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<OpenIdConnectOptions>, OpenIdConnectPostConfigureOptions>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<OAuthOptions>, OAuthPostConfigureOptions<OAuthOptions, OAuthHandler<OAuthOptions>>>());
        Wrap<OAuthOptions>(services);
        Wrap<OpenIdConnectOptions>(services);
    }

    /// <summary>
    /// Handles wrap visitor provider registration.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    private static void Wrap<T>(IServiceCollection services) where T : class, new()
    {
        var previous = services.LastOrDefault(s => s.ServiceType == typeof(IOptionsMonitor<T>));
        if (previous != null)
        {
            services.Remove(previous);
        }

        services.AddSingleton<IOptionsMonitor<T>>(sp =>
        {
            var fallback = previous == null ? ActivatorUtilities.CreateInstance<OptionsMonitor<T>>(sp) :
                (IOptionsMonitor<T>)(previous.ImplementationInstance ?? previous.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, previous.ImplementationType!));
            return new VisitorProviderOptionsMonitor<T>(fallback, sp, sp.GetRequiredService<IHttpContextAccessor>(), previous?.ImplementationInstance == null);
        });
    }
}
