using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
namespace Wafish.Plugin.ExternalLogin;

internal sealed class VisitorProviderOptionsMonitor<T>(IOptionsMonitor<T> fallback, IServiceProvider services, IHttpContextAccessor accessor, bool ownsFallback) : IOptionsMonitor<T>, IDisposable where T : class
{
    public T CurrentValue => Get(Options.DefaultName);
    public T Get(string? name) => services.GetRequiredService<VisitorProviderManager>().TryOptions<T>(name ?? Options.DefaultName, accessor.HttpContext, out var value) ? value! : fallback.Get(name);
    public IDisposable? OnChange(Action<T, string?> listener) => fallback.OnChange(listener);
    public void Dispose() { if (ownsFallback && fallback is IDisposable disposable) disposable.Dispose(); }
}
internal static class VisitorProviderRegistration
{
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
        Wrap<OAuthOptions>(services); Wrap<OpenIdConnectOptions>(services);
    }
    private static void Wrap<T>(IServiceCollection services) where T : class, new()
    {
        var previous = services.LastOrDefault(s => s.ServiceType == typeof(IOptionsMonitor<T>));
        if (previous != null) services.Remove(previous);
        services.AddSingleton<IOptionsMonitor<T>>(sp =>
        {
            var fallback = previous == null ? ActivatorUtilities.CreateInstance<OptionsMonitor<T>>(sp) :
                (IOptionsMonitor<T>)(previous.ImplementationInstance ?? previous.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, previous.ImplementationType!));
            return new VisitorProviderOptionsMonitor<T>(fallback, sp, sp.GetRequiredService<IHttpContextAccessor>(), previous?.ImplementationInstance == null);
        });
    }
}
