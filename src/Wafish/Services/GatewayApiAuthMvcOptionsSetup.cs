using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Wafish.Services;

/// <summary>
/// Configures MVC conventions for gateway API authentication.
/// Registers <see cref="GatewayApiAuthConvention"/> on the GatewayConfigController.
/// </summary>
public sealed class GatewayApiAuthMvcOptionsSetup : IConfigureOptions<MvcOptions>
{
    /// <inheritdoc/>
    public void Configure(MvcOptions options)
    {
        options.Conventions.Add(new GatewayApiAuthConvention());
    }
}
