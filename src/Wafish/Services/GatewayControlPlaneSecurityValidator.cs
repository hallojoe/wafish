using Wafish.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
namespace Wafish.Services;

/// <summary>
/// Holds the settings that control gateway control plane.
/// </summary>
internal sealed class GatewayControlPlaneOptions
{
    public bool EnableRegistration { get; set; }
}

/// <summary>
/// Checks gateway control plane security rules before callers use the result.
/// </summary>
/// <param name="registration">The registration included in this gateway control plane security validator.</param>
/// <param name="auth">The options that supply settings for gateway control plane security validator.</param>
/// <param name="policy">The policy included in this gateway control plane security validator.</param>
internal sealed class GatewayControlPlaneSecurityValidator(GatewayControlPlaneOptions registration,
    IOptions<GatewayApiAuthOptions> auth, ControlPlaneAccessPolicy policy) : IHostedService
{
    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (registration.EnableRegistration)
        {
            policy.ValidateStartup(auth.Value.Mode == GatewayApiAuthMode.None);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
