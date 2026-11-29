using Microsoft.AspNetCore.Mvc;
using Wafish.Dashboard.Infrastructure.Auth;
using Wafish.Infrastructure.State;
using Wafish.Services;

namespace Wafish.Dashboard.Modules.GatewayConfig.Controllers;

/// <summary>
/// Carries the input for the destination maintenance request.
/// </summary>
/// <param name="ClusterId">The configured ID of the destination cluster.</param>
/// <param name="DestinationId">The ID of the destination within its cluster.</param>
/// <param name="Reason">The reason included in this destination maintenance request.</param>
/// <param name="DurationSeconds">The duration in seconds.</param>
/// <param name="AllowRecoveryProbes">The allow recovery probes included in this destination maintenance request.</param>
public sealed record DestinationMaintenanceRequest(string ClusterId, string DestinationId, string Reason, int DurationSeconds, bool AllowRecoveryProbes = false);

/// <summary>
/// Exposes operations that change whether a destination can receive traffic.
/// </summary>
/// <param name="maintenance">The store that maintains i destination maintenance data.</param>
/// <param name="configuration">The service that provides i dynamic YARP config operations.</param>
/// <param name="audit">The audit included in this destination maintenance.</param>
[ApiController]
[Route("api/circuit-breaker/maintenance")]
[RequestSizeLimit(8192)]
public sealed class DestinationMaintenanceController(IDestinationMaintenanceStore maintenance, IDynamicYarpConfigService configuration,
    IConfigChangeAuditLog audit) : ControllerBase
{
    /// <summary>
    /// Returns the available destination maintenance data for the HTTP request.
    /// </summary>
    [HttpGet]
    [DashboardPermission(DashboardPermission.Read)]
    public IActionResult Get() => Ok(maintenance.GetAll());

    /// <summary>
    /// Handles put destination maintenance.
    /// </summary>
    /// <param name="request">The request used for destination maintenance.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    [HttpPut]
    [DashboardPermission(DashboardPermission.PluginManagement)]
    public IActionResult Put(DestinationMaintenanceRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cluster = configuration.GetDynamicConfig()?.Clusters.FirstOrDefault(c => c.Config.ClusterId == request.ClusterId);
        if (cluster?.Config.Destinations?.ContainsKey(request.DestinationId) != true)
        {
            return NotFound(new { code = 404, message = "The destination does not exist." });
        }

        try
        {
            var window = maintenance.Set(request.ClusterId, request.DestinationId, DashboardPermissionService.Actor(HttpContext),
                request.Reason, TimeSpan.FromSeconds(request.DurationSeconds), request.AllowRecoveryProbes);
            audit.RecordSuccess("DestinationMaintenance", request.ClusterId + "/" + request.DestinationId, window.Actor, after: window);
            return Ok(window);
        }
        catch (ArgumentException error)
        {
            return BadRequest(new { code = 400, message = error.Message });
        }
        catch (InvalidOperationException error)
        {
            return StatusCode(409, new { code = 409, message = error.Message });
        }
    }

    /// <summary>
    /// Removes the requested destination maintenance and returns the operation result.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinationId">The ID of the destination within its cluster.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    [HttpDelete]
    [DashboardPermission(DashboardPermission.PluginManagement)]
    public IActionResult Delete([FromQuery] string clusterId, [FromQuery] string destinationId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!maintenance.Remove(clusterId, destinationId))
        {
            return NotFound();
        }

        audit.RecordSuccess("CancelDestinationMaintenance", clusterId + "/" + destinationId, DashboardPermissionService.Actor(HttpContext));
        return NoContent();
    }
}
