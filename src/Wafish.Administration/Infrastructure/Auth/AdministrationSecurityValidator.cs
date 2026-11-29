using Wafish.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
namespace Wafish.Dashboard.Infrastructure.Auth;

/// <summary>
/// Checks administration authentication settings before the host accepts requests.
/// </summary>
/// <param name="options">The options that supply settings for administration security validator.</param>
/// <param name="policy">The policy included in this administration security validator.</param>
internal sealed class AdministrationSecurityValidator(IOptions<DashboardOptions> options,
    ControlPlaneAccessPolicy policy) : IHostedService
{
    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        policy.ValidateStartup(options.Value.Auth.AuthMode == DashboardAuthMode.None && options.Value.Auth.AuthorizeRequest == null);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
