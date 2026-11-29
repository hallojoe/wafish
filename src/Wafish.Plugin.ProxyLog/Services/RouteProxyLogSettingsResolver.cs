using Wafish.Plugins;
using Wafish.Services;

namespace Wafish.Plugin.ProxyLog.Services;

/// <summary>
/// Holds the settings that control route proxy log.
/// </summary>
/// <param name="CaptureRequestHeaders">The capture request headers included in this route proxy log settings.</param>
/// <param name="CaptureResponseHeaders">The capture response headers included in this route proxy log settings.</param>
/// <param name="RequestBodyCaptureEnabled">The request body capture enabled included in this route proxy log settings.</param>
/// <param name="ResponseBodyCaptureEnabled">The response body capture enabled included in this route proxy log settings.</param>
/// <param name="MaxBodyLength">The max body length included in this route proxy log settings.</param>
/// <param name="MaxBodyBufferBytes">The max body buffer bytes included in this route proxy log settings.</param>
/// <param name="ErrorsOnly">The errors only included in this route proxy log settings.</param>
/// <param name="SamplingEnabled">The sampling enabled included in this route proxy log settings.</param>
/// <param name="SamplingRate">The sampling rate included in this route proxy log settings.</param>
/// <param name="Redactor">The redactor included in this route proxy log settings.</param>
internal sealed record RouteProxyLogSettings(
    bool CaptureRequestHeaders,
    bool CaptureResponseHeaders,
    bool RequestBodyCaptureEnabled,
    bool ResponseBodyCaptureEnabled,
    int MaxBodyLength,
    int MaxBodyBufferBytes,
    bool ErrorsOnly,
    bool SamplingEnabled,
    double SamplingRate,
    RouteLogRedactor Redactor);

/// <summary>
/// Finds the effective request logging settings for a proxied route.
/// </summary>
internal static class RouteProxyLogSettingsResolver
{
    /// <summary>
    /// Attempts to resolve and reports whether it succeeds.
    /// </summary>
    /// <param name="plan">The plan used for route proxy log settings resolver.</param>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="defaults">The defaults used for route proxy log settings resolver.</param>
    /// <param name="settings">Receives the settings when the operation succeeds.</param>
    public static bool TryResolve(
        GatewayPluginExecutionPlan plan,
        string? routeId,
        ProxyLogRuntimeSnapshot defaults,
        out RouteProxyLogSettings settings)
    {
        settings = default!;
        if (string.IsNullOrWhiteSpace(routeId) || !plan.ProxyLogByRoute.TryGetValue(routeId, out var binding))
        {
            return false;
        }

        settings = new RouteProxyLogSettings(
            binding.CaptureRequestHeaders ?? true,
            binding.CaptureResponseHeaders ?? true,
            binding.RequestBodyCaptureEnabled ?? binding.EnableRequestBodyCapture ?? binding.EnableProxyRequestBodyCapture
                ?? defaults.RequestBodyCaptureEnabled,
            binding.ResponseBodyCaptureEnabled ?? binding.EnableResponseBodyCapture ?? binding.EnableProxyResponseBodyCapture
                ?? defaults.ResponseBodyCaptureEnabled,
            Math.Clamp(binding.MaxBodyLength ?? binding.LogMaxBodyLength ?? defaults.MaxBodyLength, 0, 1024 * 1024),
            Math.Clamp(binding.MaxBodyBufferBytes ?? binding.LogMaxBodyBufferBytes ?? defaults.MaxBodyBufferBytes, 0, 1024 * 1024),
            binding.ErrorsOnly ?? binding.LogErrorsOnly ?? defaults.ErrorsOnly,
            binding.SamplingEnabled ?? binding.EnableSampling ?? binding.EnableLogSampling ?? defaults.SamplingEnabled,
            Math.Clamp(binding.SamplingRate ?? binding.LogSamplingRate ?? defaults.SamplingRate, 0d, 1d),
            new RouteLogRedactor(binding.RedactHeaders, binding.RedactJsonPaths));
        return true;
    }
}
