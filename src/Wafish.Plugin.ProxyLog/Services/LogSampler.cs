using Wafish.Infrastructure.Middleware;
using Microsoft.Extensions.Options;

namespace Wafish.Plugin.ProxyLog.Services;

/// <summary>
/// Sampling decision engine. Randomness controls log volume, not security decisions.
/// </summary>
public sealed class LogSampler : ILogSampler
{
    private readonly ProxyLogRuntimeSettings _runtimeSettings;

    /// <summary>
    /// Creates an instance of <see cref="LogSampler"/> with the supplied inputs.
    /// </summary>
    /// <param name="runtimeSettings">The runtime settings used for log sampler.</param>
    public LogSampler(ProxyLogRuntimeSettings runtimeSettings)
    {
        _runtimeSettings = runtimeSettings;
    }

    /// <inheritdoc/>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S2245",
        Justification = "Statistical log sampling requires no cryptographic unpredictability. It does not generate credentials or authorize requests.")]
    public bool ShouldSample()
    {
        var settings = _runtimeSettings.Current;
        if (!settings.SamplingEnabled || settings.SamplingRate >= 1.0)
        {
            return true;
        }

        return settings.SamplingRate > 0 && Random.Shared.NextDouble() < settings.SamplingRate;
    }
}
