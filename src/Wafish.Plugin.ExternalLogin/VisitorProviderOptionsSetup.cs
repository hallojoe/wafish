using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
namespace Wafish.Plugin.ExternalLogin;

internal interface IVisitorProviderOptionsSetup;
internal sealed class VisitorProviderOptionsSetup<T>(string name, Action<T> configure) : IConfigureNamedOptions<T>, IVisitorProviderOptionsSetup where T : class
{
    public void Configure(string? optionName, T options) { if (optionName == name) configure(options); }
    public void Configure(T options) => Configure(Microsoft.Extensions.Options.Options.DefaultName, options);
}
internal sealed record VisitorAuthenticationProtection(IDataProtectionProvider Provider);
