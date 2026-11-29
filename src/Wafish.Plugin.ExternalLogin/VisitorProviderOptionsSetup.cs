using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
namespace Wafish.Plugin.ExternalLogin;

/// <summary>
/// Defines the operations that callers use for visitor provider options setup.
/// </summary>
internal interface IVisitorProviderOptionsSetup;
/// <summary>
/// Applies the configuration callback for one named visitor authentication scheme.
/// </summary>
/// <param name="name">The name included in this visitor provider options setup.</param>
/// <param name="configure">The configure included in this visitor provider options setup.</param>
internal sealed class VisitorProviderOptionsSetup<T>(string name, Action<T> configure) : IConfigureNamedOptions<T>, IVisitorProviderOptionsSetup where T : class
{
    /// <summary>
    /// Configures visitor provider options setup for the host.
    /// </summary>
    /// <param name="optionName">The option name used for visitor provider options setup.</param>
    /// <param name="options">The options used for visitor provider options setup.</param>
    public void Configure(string? optionName, T options)
    {
        if (optionName == name)
        {
            configure(options);
        }
    }

    /// <inheritdoc/>
    public void Configure(T options) => Configure(Options.DefaultName, options);
}
/// <summary>
/// Provides data protection for visitor authentication state.
/// </summary>
/// <param name="Provider">The provider included in this visitor authentication protection.</param>
internal sealed record VisitorAuthenticationProtection(IDataProtectionProvider Provider);
