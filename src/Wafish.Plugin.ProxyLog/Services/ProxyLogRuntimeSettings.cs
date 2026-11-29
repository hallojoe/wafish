using Microsoft.Extensions.Options;

namespace Wafish.Plugin.ProxyLog.Services;

/// <summary>
/// Thread-safe immutable snapshot of log settings used by the proxy hot path.
/// </summary>
/// <param name="PersistenceEnabled">The persistence enabled included in this proxy log runtime snapshot.</param>
/// <param name="MetaRetentionDays">The meta retention days included in this proxy log runtime snapshot.</param>
/// <param name="BodyRetentionDays">The body retention days included in this proxy log runtime snapshot.</param>
/// <param name="RequestBodyCaptureEnabled">The request body capture enabled included in this proxy log runtime snapshot.</param>
/// <param name="ResponseBodyCaptureEnabled">The response body capture enabled included in this proxy log runtime snapshot.</param>
/// <param name="MaxBodyLength">The max body length included in this proxy log runtime snapshot.</param>
/// <param name="MaxBodyBufferBytes">The max body buffer bytes included in this proxy log runtime snapshot.</param>
/// <param name="SamplingEnabled">The sampling enabled included in this proxy log runtime snapshot.</param>
/// <param name="SamplingRate">The sampling rate included in this proxy log runtime snapshot.</param>
/// <param name="ErrorsOnly">The errors only included in this proxy log runtime snapshot.</param>
/// <param name="MinLogLevelNumeric">The min log level numeric included in this proxy log runtime snapshot.</param>
public sealed record ProxyLogRuntimeSnapshot(
    bool PersistenceEnabled,
    int MetaRetentionDays,
    int BodyRetentionDays,
    bool RequestBodyCaptureEnabled,
    bool ResponseBodyCaptureEnabled,
    int MaxBodyLength,
    int MaxBodyBufferBytes,
    bool SamplingEnabled,
    double SamplingRate,
    bool ErrorsOnly,
    int MinLogLevelNumeric);

/// <summary>
/// Holds the settings that control proxy log runtime.
/// </summary>
public sealed class ProxyLogRuntimeSettings
{
    private ProxyLogRuntimeSnapshot _current;

    /// <summary>
    /// Creates an instance of <see cref="ProxyLogRuntimeSettings"/> with the supplied inputs.
    /// </summary>
    /// <param name="options">The options that supply settings for proxy log runtime settings.</param>
    public ProxyLogRuntimeSettings(IOptions<ProxyLogPluginOptions> options)
    {
        _current = FromOptions(options.Value);
    }

    public ProxyLogRuntimeSnapshot Current => Volatile.Read(ref _current);

    /// <summary>
    /// Atomically replace the current snapshot with a new one.
    /// Called by the settings API to hot-reload ProxyLog configuration without restart.
    /// </summary>
    /// <param name="snapshot">The snapshot used for proxy log runtime settings.</param>
    public void Update(ProxyLogRuntimeSnapshot snapshot)
    {
        Volatile.Write(ref _current, snapshot);
    }

    /// <summary>
    /// Atomically replace the current snapshot by applying changes via the selector function.
    /// </summary>
    /// <param name="updater">The updater used for proxy log runtime settings.</param>
    public void Update(Func<ProxyLogRuntimeSnapshot, ProxyLogRuntimeSnapshot> updater)
    {
        var current = Volatile.Read(ref _current);
        Volatile.Write(ref _current, updater(current));
    }

    /// <summary>
    /// Creates a value from the supplied options.
    /// </summary>
    /// <param name="options">The options used for proxy log runtime settings.</param>
    private static ProxyLogRuntimeSnapshot FromOptions(ProxyLogPluginOptions options) => new(
        options.LogPersistenceEnabled,
        options.LogMetaRetentionDays,
        options.LogBodyRetentionDays,
        options.EnableProxyRequestBodyCapture,
        options.EnableProxyResponseBodyCapture,
        options.LogMaxBodyLength,
        options.LogMaxBodyBufferBytes,
        options.EnableLogSampling,
        options.LogSamplingRate,
        options.LogErrorsOnly,
        ParseLogLevel(options.MinLogLevel));

    /// <summary>
    /// Reads the supplied input as log level.
    /// </summary>
    /// <param name="level">The level to parse.</param>
    private static int ParseLogLevel(string? level) => level switch
    {
        "Critical" => 4,
        "Error" => 3,
        "Warning" => 2,
        "Information" => 1,
        _ => 0
    };
}
