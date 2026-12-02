using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wafish.Plugins;
using Wafish.Services;
using Wafish.Storage;

namespace Wafish.Runtime.Management;

/// <summary>
/// Contains an allowlisted operational snapshot. Request headers, URLs, bodies, and plugin settings stay local.
/// </summary>
internal sealed record GatewayInspection(DateTimeOffset Collected, bool Ready, long ActiveRevision, long SnapshotVersion,
    int RouteCount, InspectionRoute[] Routes, int ClusterCount, string[] Clusters, InspectionPlugin[] Plugins,
    InspectionMetrics? LastFiveMinutes, InspectionLog[]? RecentLogs);

/// <summary>
/// Identifies an active route and its assigned cluster.
/// </summary>
internal sealed record InspectionRoute(string Route, string? Cluster);

/// <summary>
/// Reports plugin activation and health.
/// </summary>
internal sealed record InspectionPlugin(string Id, bool Enabled, string Health);

/// <summary>
/// Summarizes persisted traffic from the previous five minutes.
/// </summary>
internal sealed record InspectionMetrics(long Requests, long Errors, double AverageLatencyMs);

/// <summary>
/// Contains the timestamp and numeric outcome of a request.
/// </summary>
internal sealed record InspectionLog(string Timestamp, int StatusCode, double ElapsedMs);

/// <summary>
/// Collects requested snapshots independently of the configuration polling loop.
/// </summary>
internal sealed class GatewayInspectionWorker(ManagedGatewayOptions options, ManagedGatewayState state, IServiceProvider services,
    ILogger<GatewayInspectionWorker> logger) : BackgroundService
{
    private readonly Channel<Guid> _requests = Channel.CreateBounded<Guid>(1);

    /// <summary>
    /// Queues the controller's request without delaying configuration activation.
    /// </summary>
    /// <param name="id">The controller's inspection request identifier.</param>
    internal void Request(Guid id) => _requests.Writer.TryWrite(id);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var id in _requests.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(20));
                var inspection = await CollectAsync(deadline.Token);
                using var certificate = options.ClientCertificate();
                using var client = CreateClient(options, certificate);
                using var response = await client.PostAsJsonAsync($"_wafish/management/v1/gateways/{options.GatewayId}/inspections/{id:D}",
                    inspection, ManagedConfigurationRules.Json, deadline.Token);
                response.EnsureSuccessStatusCode();
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Gateway inspection failed: {Failure}", error.GetType().Name);
            }
        }
    }

    /// <summary>
    /// Reads a bounded selection of current runtime state.
    /// </summary>
    /// <param name="token">The collection deadline.</param>
    private async Task<GatewayInspection> CollectAsync(CancellationToken token)
    {
        var collected = DateTimeOffset.UtcNow;
        var publisher = services.GetRequiredService<IGatewaySnapshotPublisher>();
        var gate = GatewayPublicationCoordinator.For(publisher).Gate;
        await gate.WaitAsync(token);
        GatewaySnapshot snapshot;
        GatewayReport report;
        try
        {
            snapshot = publisher.Current;
            report = state.Report;
        }
        finally
        {
            gate.Release();
        }
        var plugins = services.GetRequiredService<IGatewayPluginManager>().GetPluginStates();
        var repository = services.GetService<IProxyLogRepository>();
        var stats = repository == null ? null : await repository.GetStatsAsync(5, token);
        var logs = repository == null ? null : (await repository.SearchAsync(1, 25, ct: token)).Items;
        return new(collected, report.Active > 0, report.Active, snapshot.Version, snapshot.Routes.Length,
            snapshot.Routes.Take(100).Select(r => new InspectionRoute(r.RouteId, r.ClusterId)).ToArray(), snapshot.Clusters.Length,
            snapshot.Clusters.Take(100).Select(c => c.ClusterId).ToArray(),
            plugins.Take(100).Select(p => new InspectionPlugin(p.Manifest.Id, p.Enabled, p.Health)).ToArray(),
            stats == null ? null : new(stats.TotalRequests, stats.ErrorCount, stats.AvgLatencyMs),
            logs?.Select(l => new InspectionLog(l.Timestamp, l.StatusCode, l.ElapsedMs)).ToArray());
    }

    /// <summary>
    /// Creates a management client with the gateway's certificate and controller trust settings.
    /// </summary>
    /// <param name="options">The managed gateway settings.</param>
    /// <param name="certificate">The certificate owned by the calling poll.</param>
    internal static HttpClient CreateClient(ManagedGatewayOptions options, X509Certificate2 certificate)
    {
        if (!certificate.HasPrivateKey)
        {
            throw new InvalidOperationException("Managed gateway certificate needs a private key.");
        }
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        handler.ClientCertificates.Add(certificate);
        if (options.ControllerTrustRoots.Length > 0)
        {
            handler.ServerCertificateCustomValidationCallback = (_, server, chain, errors) =>
                ManagedGatewayWorker.ValidateServer(server, chain, errors, options);
        }
        return new HttpClient(handler) { BaseAddress = options.Controller, Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = ManagedConfigurationRules.MaximumBytes + 4096 };
    }
}
