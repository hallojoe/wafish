using Wafish.Dashboard.Infrastructure.Alert;
using Wafish.Dashboard.Infrastructure.Deployment;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Wafish.Dashboard.Infrastructure.HostedServices;

/// <summary>
/// Periodically checks whether the <c>Kestrel:Endpoints</c> configuration has changed
/// since startup. Kestrel cannot rebind ports at runtime, so this detector only
/// emits warnings/alerts — actual re-binding requires a process restart.
/// </summary>
public class KestrelEndpointChangeDetector : IHostedService, IDisposable
{
    private readonly IConfiguration _config;
    private readonly EndpointRoleResolver _resolver;
    private readonly IGatewayAlertService _alertService;
    private readonly DeploymentRestartState _restartState;
    private readonly ILogger<KestrelEndpointChangeDetector> _logger;
    private readonly Dictionary<string, string> _originalEndpoints;
    private readonly Dictionary<string, string?> _originalRestartBoundSettings;
    private string? _lastAlertSignature;
    private Timer? _checkTimer;

    /// <summary>
    /// Creates an instance of <see cref="KestrelEndpointChangeDetector"/> with the supplied inputs.
    /// </summary>
    /// <param name="config">The configuration source to read for this operation.</param>
    /// <param name="resolver">The resolver used for kestrel endpoint change detector.</param>
    /// <param name="alertService">The alert service used for kestrel endpoint change detector.</param>
    /// <param name="restartState">The restart state used for kestrel endpoint change detector.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public KestrelEndpointChangeDetector(
        IConfiguration config,
        EndpointRoleResolver resolver,
        IGatewayAlertService alertService,
        DeploymentRestartState restartState,
        ILogger<KestrelEndpointChangeDetector> logger)
    {
        _config = config;
        _resolver = resolver;
        _alertService = alertService;
        _restartState = restartState;
        _logger = logger;
        _originalEndpoints = config.GetSection("Kestrel:Endpoints").GetChildren()
            .Select(e => new { e.Key, Endpoint = NormalizeEndpoint(e["Url"]) })
            .Where(e => e.Endpoint != null)
            .ToDictionary(e => e.Key, e => e.Endpoint!, StringComparer.OrdinalIgnoreCase);
        _originalRestartBoundSettings = CaptureRestartBoundSettings(config);
    }

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _checkTimer = new Timer(_ => CheckForChanges(), null,
            TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Checks the required conditions for for changes.
    /// </summary>
    private void CheckForChanges()
    {
        var currentSection = _config.GetSection("Kestrel:Endpoints");
        var currentEndpoints = currentSection.GetChildren()
            .Select(e => new { e.Key, Endpoint = NormalizeEndpoint(e["Url"]) })
            .Where(e => e.Endpoint != null)
            .ToDictionary(e => e.Key, e => e.Endpoint!, StringComparer.OrdinalIgnoreCase);

        bool changed = false;
        if (currentEndpoints.Count != _originalEndpoints.Count)
        {
            changed = true;
        }
        else
        {
            foreach (var kvp in _originalEndpoints)
            {
                if (!currentEndpoints.TryGetValue(kvp.Key, out var current) || current != kvp.Value)
                {
                    changed = true;
                    break;
                }
            }
        }

        var restartSettingsChanged = DetectRestartBoundSettingChanges();

        if (changed)
        {
            _restartState.MarkRestartRequired(
                "Kestrel:Endpoints",
                "Endpoint configuration changed",
                "Changes to Kestrel:Endpoints require a process restart.",
                "Kestrel:Endpoints");
        }

        if (changed || restartSettingsChanged)
        {
            var signature = string.Join(";", currentEndpoints.OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kvp => $"{kvp.Key}={kvp.Value}")) + "|" +
                string.Join(";", _restartState.GetReasons().Select(r => r.Key));
            if (string.Equals(_lastAlertSignature, signature, StringComparison.Ordinal))
            {
                return;
            }

            _lastAlertSignature = signature;
            _logger.LogWarning("One or more restart-bound deployment settings changed. Restart required for changes to take effect.");
            _alertService.AlertCustom("DeploymentRestartRequired", "Deployment configuration requires a restart",
                "Changes to ports, TLS, process mode, or Kestrel endpoints require a process restart.", "Warning");
        }
    }

    /// <summary>
    /// Checks the conditions for detect restart bound setting changes.
    /// </summary>
    private bool DetectRestartBoundSettingChanges()
    {
        var current = CaptureRestartBoundSettings(_config);
        var changed = false;

        foreach (var original in _originalRestartBoundSettings)
        {
            current.TryGetValue(original.Key, out var value);
            if (string.Equals(original.Value, value, StringComparison.Ordinal))
            {
                continue;
            }

            changed = true;
            _restartState.MarkRestartRequired(
                original.Key,
                "Configuration requires a restart",
                $"{original.Key} changed and requires a process restart.",
                original.Key);
        }

        return changed;
    }

    /// <summary>
    /// Captures restart bound settings for later use.
    /// </summary>
    /// <param name="config">The configuration source to read for this operation.</param>
    private static Dictionary<string, string?> CaptureRestartBoundSettings(IConfiguration config)
    {
        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Gateway:Deployment:Mode"] = config["Gateway:Deployment:Mode"],
            ["Gateway:Deployment:EndpointRoles"] = FlattenSection(config.GetSection("Gateway:Deployment:EndpointRoles")),
            ["Kestrel:Certificates"] = FlattenSection(config.GetSection("Kestrel:Certificates")),
            ["Kestrel:Endpoints"] = FlattenSection(config.GetSection("Kestrel:Endpoints")),
            ["ASPNETCORE_URLS"] = Environment.GetEnvironmentVariable("ASPNETCORE_URLS")
        };
    }

    /// <summary>
    /// Combines nested section values into one sequence.
    /// </summary>
    /// <param name="section">The configuration source to read for this operation.</param>
    private static string FlattenSection(IConfiguration section)
    {
        return string.Join(";", section.AsEnumerable()
            .Where(kvp => kvp.Value != null)
            .OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kvp => $"{kvp.Key}={kvp.Value}"));
    }

    /// <summary>
    /// Converts endpoint to the expected form.
    /// </summary>
    /// <param name="url">The URL used for kestrel endpoint change detector.</param>
    private static string? NormalizeEndpoint(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return url.Trim();
        }

        return $"{uri.Scheme.ToLowerInvariant()}://{NormalizeHost(uri.Host)}:{uri.Port}";
    }

    /// <summary>
    /// Converts host to the expected form.
    /// </summary>
    /// <param name="host">The host used for kestrel endpoint change detector.</param>
    private static string NormalizeHost(string host) => host switch
    {
        "0.0.0.0" or "*" or "+" or "::" or "[::]" => "*",
        "localhost" => "127.0.0.1",
        _ => host.ToLowerInvariant()
    };

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _checkTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        _checkTimer?.Dispose();
        _checkTimer = null;
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _checkTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        _checkTimer?.Dispose();
        GC.SuppressFinalize(this);
    }
}
