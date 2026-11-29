using Wafish.Dashboard.Infrastructure.Realtime;
using Microsoft.AspNetCore.Mvc;

namespace Wafish.Dashboard.Modules.Dashboard.Controllers;

/// <summary>
/// HTTP fallback for the Overview page: serves the same snapshot that the
/// SignalR <c>OverviewUpdate</c> push delivers, so the page stays functional
/// when the realtime connection is unavailable (fallback polling path).
/// </summary>
[Route("api/overview")]
[ApiController]
public sealed class OverviewSnapshotController : ControllerBase
{
    private readonly IOverviewSnapshotProvider _snapshots;

    /// <summary>
    /// Creates an instance of <see cref="OverviewSnapshotController"/> with the supplied inputs.
    /// </summary>
    /// <param name="snapshots">The snapshots used for overview snapshot.</param>
    public OverviewSnapshotController(IOverviewSnapshotProvider snapshots)
    {
        _snapshots = snapshots;
    }

    // GET api/overview/snapshot
    /// <summary>
    /// Returns snapshot for the current operation.
    /// </summary>
    /// <param name="ct">A token that cancels the read.</param>
    [HttpGet("snapshot")]
    public async Task<IActionResult> GetSnapshot(CancellationToken ct)
    {
        var snapshot = await _snapshots.GetSnapshotAsync(ct);
        return Ok(new { code = 200, data = snapshot });
    }
}
