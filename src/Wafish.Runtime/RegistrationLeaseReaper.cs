using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wafish.Services;

namespace Wafish.Runtime;

/// <summary>
/// Expires registrations and drains destinations whose leases are no longer renewed.
/// </summary>
/// <param name="configuration">The service that provides dynamic YARP config operations.</param>
/// <param name="clock">The clock used to measure time and schedule delays.</param>
/// <param name="logger">The logger used to record events and failures.</param>
internal sealed class RegistrationLeaseReaper(DynamicYarpConfigService configuration, TimeProvider clock, ILogger<RegistrationLeaseReaper> logger) : BackgroundService
{
    /// <summary>
    /// Runs the pending registration lease reaper work and reports the result.
    /// </summary>
    /// <param name="stoppingToken">A token that cancels the operation.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var result = await configuration.ExpireInstanceLeasesAsync(stoppingToken);
                if (!result.Success)
                {
                    logger.LogWarning("Expired registration cleanup failed: {Status}", result.Status);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "Expired registration cleanup failed.");
            }
        }
    }
}
