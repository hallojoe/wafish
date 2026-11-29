using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Microsoft.Extensions.Hosting;

/// <summary>
/// Groups the paths that sample hosts use for readiness and liveness probes.
/// </summary>
/// <param name="configuration">The configuration source to read for this operation.</param>
internal sealed class HealthProbePaths(IConfiguration configuration)
{
    private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/health", "/alive",
        configuration["Gateway:Deployment:HealthCheck:Path"] ?? "/health",
        configuration["Gateway:Deployment:HealthCheck:ReadyPath"] ?? "/ready",
        configuration["Gateway:Deployment:HealthCheck:LivePath"] ?? "/live"
    };

    // Match the probe endpoint itself. A normal API below /health must still produce a trace.
    /// <summary>
    /// Tests for the probe condition.
    /// </summary>
    /// <param name="path">The path used for health probe paths.</param>
    public bool IsProbe(PathString path) => _paths.Contains(path.Value ?? "");
}
