using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wafish.Dashboard.Infrastructure.Plugin;
using Wafish.Models;
using Wafish.Plugin.ExternalLogin;
using Wafish.Plugins;
using Wafish.Services;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Runtime.Management;

/// <summary>
/// Holds the settings that control managed gateway.
/// </summary>
public sealed class ManagedGatewayOptions
{
    public required Uri Controller { get; init; }
    public required string GatewayId { get; init; }
    public required string Group { get; init; }
    public required string StateDirectory { get; init; }
    /// <summary>
    /// Return a new private-key certificate per poll. The gateway disposes each certificate.
    /// </summary>
    public required Func<X509Certificate2> ClientCertificate { get; init; }
    public X509Certificate2[] ControllerTrustRoots { get; init; } = [];
    public X509RevocationMode RevocationMode { get; init; } = X509RevocationMode.Online;
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Coordinates managed gateway state operations for the gateway runtime.
/// </summary>
public sealed class ManagedGatewayState
{
    private GatewayReport _report = new(1, 0, 0, 0, "waiting");
    public GatewayReport Report => Volatile.Read(ref _report);
    public bool Ready => Report.Active > 0;

    /// <summary>
    /// Sets managed gateway state for subsequent operations.
    /// </summary>
    /// <param name="report">The report used for managed gateway state.</param>
    internal void Set(GatewayReport report) => Volatile.Write(ref _report, report);
}

/// <summary>
/// Validates and prepares configuration before publication. Files contain configuration references, never private credentials.
/// </summary>
/// <param name="services">The service provider used to resolve dependencies.</param>
/// <param name="options">The options included in this managed gateway activator.</param>
/// <param name="state">The state included in this managed gateway activator.</param>
public sealed class ManagedGatewayActivator(IServiceProvider services, ManagedGatewayOptions options, ManagedGatewayState state)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ManagedRevision? _unsaved;

    /// <summary>
    /// Applies managed gateway activator to the current operation.
    /// </summary>
    /// <param name="revision">The revision used for managed gateway activator.</param>
    /// <param name="persist">The persist used for managed gateway activator.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public async Task ApplyAsync(ManagedRevision revision, bool persist, CancellationToken cancellationToken)
    {
        if (revision.Group != options.Group || revision.Revision < 1)
        {
            throw new ArgumentException("Wrong deployment group or revision.");
        }

        ManagedConfigurationRules.Validate(revision.Configuration);
        await _gate.WaitAsync(cancellationToken);

        try
        {
            if (revision.Revision <= state.Report.Active)
            {
                return;
            }

            var config = JsonSerializer.Deserialize<ManagedConfiguration>(JsonSerializer.Serialize(revision.Configuration, ManagedConfigurationRules.Json), ManagedConfigurationRules.Json)!;
            var runtime = services.GetRequiredService<IConfigurationChangeSetRuntime>();
            runtime.Validate(config.Bindings);
            var providerManager = services.GetService<VisitorProviderManager>();
            if (config.VisitorProviders != null)
            {
                await (providerManager ?? throw new ArgumentException("Live providers are not enabled.")).StartAsync(cancellationToken);
            }

            await using var providers = config.VisitorProviders == null ? null : providerManager!.Prepare(config.VisitorProviders);
            var media = services.GetService<Plugin.Media.MediaCatalog>();
            if (config.MediaSources != null && media?.AllowManagedSources != true)
            {
                throw new ArgumentException("Managed media sources are disabled on this gateway.");
            }
            var sources = media?.Prepare(config.MediaSources ?? []);
            var publisher = services.GetRequiredService<IGatewaySnapshotPublisher>();
            var coordinator = GatewayPublicationCoordinator.For(publisher);
            await coordinator.Gate.WaitAsync(cancellationToken);

            try
            {
                media?.Stage(sources);
                var snapshot = await services.GetRequiredService<IGatewaySnapshotCompiler>().CompileAsync(config.Routes, config.Clusters,
                    Math.Max(revision.Revision, publisher.Current.Version + 1), cancellationToken, config.Bindings,
                    ManagedConfigurationRules.Uids(config.RouteUids, config.Routes.Select(r => r.RouteId), "route"),
                    ManagedConfigurationRules.Uids(config.ClusterUids, config.Clusters.Select(c => c.ClusterId), "cluster"));
                var validator = services.GetRequiredService<IConfigValidator>();

                foreach (var route in snapshot.Routes)
                {
                    if ((await validator.ValidateRouteAsync(route).AsTask().WaitAsync(cancellationToken)).Count > 0)
                    {
                        throw new ArgumentException("Invalid managed route.");
                    }
                }

                foreach (var cluster in snapshot.Clusters)
                {
                    if ((await validator.ValidateClusterAsync(cluster).AsTask().WaitAsync(cancellationToken)).Count > 0)
                    {
                        throw new ArgumentException("Invalid managed cluster.");
                    }
                }

                await using var preparation = await runtime.PrepareAsync(config.Bindings, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                await preparation.CommitAsync(CancellationToken.None);
                providers?.Commit();
                media?.Activate(sources!);
                publisher.Publish(snapshot);
                coordinator.Published(snapshot);
                services.GetRequiredService<WafishProxyConfigProvider>().ApplyFromDynamic(
                    snapshot.Routes.Select(r => new DynamicRouteConfig { Config = r, RouteUid = snapshot.RouteUidsById[r.RouteId], Source = "controller" }).ToArray(),
                    snapshot.Clusters.Select(c => new DynamicClusterConfig { Config = c, ClusterUid = ManagedConfigurationRules.Uids(config.ClusterUids, config.Clusters.Select(x => x.ClusterId), "cluster").Single(p => p.Value == c.ClusterId).Key, Source = "controller" }).ToArray(), revision.Revision);
                state.Set(new(1, revision.Revision, revision.Revision, revision.Revision, "active", state.Report.Observation));
                if (persist)
                {
                    _unsaved = revision;
                    await SavePendingAsync();
                }
            }
            finally
            {
                media?.Stage(null);
                coordinator.Gate.Release();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Handles retry save.
    /// </summary>
    public async Task RetrySaveAsync()
    {
        await _gate.WaitAsync();

        try
        {
            await SavePendingAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Saves pending for later use.
    /// </summary>
    private async Task SavePendingAsync()
    {
        if (_unsaved is not { } pending)
        {
            return;
        }

        await SaveAsync(pending);
        _unsaved = null;
        state.Set(state.Report with { Outcome = "active" });
    }
    private string FilePath => Path.Combine(options.StateDirectory, "managed-active.json");

    /// <summary>
    /// Handles restore managed gateway activator.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public async Task RestoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(FilePath))
        {
            return;
        }

        var info = new FileInfo(FilePath);
        if (info.Length > ManagedConfigurationRules.MaximumBytes + 4096)
        {
            throw new InvalidDataException("Oversized recovery file.");
        }

        await using var stream = File.OpenRead(FilePath);
        var revision = await JsonSerializer.DeserializeAsync<ManagedRevision>(stream, ManagedConfigurationRules.Json, cancellationToken)
            ?? throw new InvalidDataException("Invalid recovery file.");
        await ApplyAsync(revision, false, cancellationToken);
    }

    /// <summary>
    /// Saves managed gateway activator for later use.
    /// </summary>
    /// <param name="revision">The revision to persist.</param>
    private async Task SaveAsync(ManagedRevision revision)
    {
        Directory.CreateDirectory(options.StateDirectory);
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                await JsonSerializer.SerializeAsync(stream, revision, ManagedConfigurationRules.Json);
                stream.Flush(true);
            }
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch
        {
            state.Set(state.Report with { Outcome = "storage-failed" });
            throw;
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}

/// <summary>
/// Coordinates managed gateway worker operations for the gateway runtime.
/// </summary>
/// <param name="options">The options included in this managed gateway worker.</param>
/// <param name="state">The state included in this managed gateway worker.</param>
/// <param name="activator">The activator included in this managed gateway worker.</param>
/// <param name="logger">The logger used to record events and failures.</param>
internal sealed class ManagedGatewayWorker(ManagedGatewayOptions options, ManagedGatewayState state, ManagedGatewayActivator activator,
    ILogger<ManagedGatewayWorker> logger) : BackgroundService
{
    /// <summary>
    /// Validates server before it is used.
    /// </summary>
    /// <param name="certificate">The certificate to check before use.</param>
    /// <param name="supplied">The supplied to check before use.</param>
    /// <param name="errors">The errors to check before use.</param>
    /// <param name="options">The options to check before use.</param>
    internal static bool ValidateServer(X509Certificate2? certificate, X509Chain? supplied, System.Net.Security.SslPolicyErrors errors, ManagedGatewayOptions options)
    {
        if (certificate == null || (errors & ~System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors) != 0)
        {
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(options.ControllerTrustRoots);
        if (supplied != null)
        {
            foreach (var element in supplied.ChainElements)
            {
                chain.ChainPolicy.ExtraStore.Add(element.Certificate);
            }
        }

        chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1"));
        chain.ChainPolicy.RevocationMode = options.RevocationMode;
        chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(5);
        return chain.Build(certificate);
    }

    /// <summary>
    /// Runs the pending managed gateway worker work and reports the result.
    /// </summary>
    /// <param name="stoppingToken">A token that cancels the operation.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await activator.RestoreAsync(stoppingToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning("Managed recovery failed: {Failure}", error.GetType().Name);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await activator.RetrySaveAsync();
                using var certificate = options.ClientCertificate();
                if (!certificate.HasPrivateKey)
                {
                    throw new InvalidOperationException("Managed gateway certificate needs a private key.");
                }

                using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                handler.ClientCertificates.Add(certificate);
                if (options.ControllerTrustRoots.Length > 0)
                {
                    handler.ServerCertificateCustomValidationCallback = (_, server, chain, errors) =>
                        ValidateServer(server, chain, errors, options);
                }

                using var client = new HttpClient(handler) { BaseAddress = options.Controller, Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = ManagedConfigurationRules.MaximumBytes + 4096 };
                using var response = await client.PostAsJsonAsync("_wafish/management/v1/gateways/" + options.GatewayId + "/poll", state.Report, ManagedConfigurationRules.Json, stoppingToken);
                if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
                {
                    using var status = await client.GetAsync("_wafish/management/v1/gateways/" + options.GatewayId + "/state", stoppingToken);
                    status.EnsureSuccessStatusCode();
                    var observed = JsonSerializer.Deserialize<GatewayPoll>(await status.Content.ReadAsByteArrayAsync(stoppingToken), ManagedConfigurationRules.Json)!;
                    if (observed.Protocol != 1 || observed.Observation < 0)
                    {
                        throw new InvalidDataException("Invalid gateway observation.");
                    }

                    state.Set(state.Report with { Observation = observed.Observation });
                }
                response.EnsureSuccessStatusCode();
                // Buffer with HttpClient's explicit response limit before parsing.
                var content = await response.Content.ReadAsByteArrayAsync(stoppingToken);
                var poll = JsonSerializer.Deserialize<GatewayPoll>(content, ManagedConfigurationRules.Json) ?? throw new InvalidDataException("Empty controller reply.");
                if (poll.Protocol != 1 || poll.Desired < state.Report.Desired || poll.Update is { } next && next.Revision != poll.Desired)
                {
                    throw new InvalidDataException("Invalid controller revision.");
                }

                state.Set(state.Report with { Desired = poll.Desired, Observation = poll.Observation });
                if (poll.Update is { } update)
                {
                    state.Set(state.Report with { Downloaded = update.Revision });
                    await activator.ApplyAsync(update, true, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                if (state.Report.Outcome != "storage-failed" && state.Report.Downloaded > state.Report.Active)
                {
                    state.Set(state.Report with { Outcome = "rejected" });
                }

                logger.LogWarning("Managed poll or activation failed: {Failure}", error.GetType().Name);
            }

            await Task.Delay(options.PollInterval, stoppingToken);
        }
    }
}

/// <summary>
/// Provides extension methods to configure managed gateway in the host.
/// </summary>
public static class ManagedGatewayExtensions
{
    /// <summary>
    /// Adds Wafish managed gateway to the current configuration or collection.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    /// <param name="options">The options used for managed gateway.</param>
    public static IServiceCollection AddWafishManagedGateway(this IServiceCollection services, ManagedGatewayOptions options)
    {
        if (options.Controller.Scheme != "https" || !string.IsNullOrEmpty(options.Controller.UserInfo) || !string.IsNullOrEmpty(options.Controller.Query) ||
            !string.IsNullOrEmpty(options.Controller.Fragment) || !options.Controller.AbsolutePath.EndsWith('/') || !ManagedConfigurationRules.Id(options.GatewayId) ||
            !ManagedConfigurationRules.Id(options.Group) || !Path.IsPathFullyQualified(options.StateDirectory) || options.PollInterval < TimeSpan.FromSeconds(1) || options.PollInterval > TimeSpan.FromMinutes(5))
        {
            throw new ArgumentException("Invalid managed gateway options.");
        }

        if (services.Any(s => s.ServiceType == typeof(ManagedGatewayOptions)))
        {
            throw new InvalidOperationException("Managed gateway already registered.");
        }

        services.AddSingleton(options);
        services.AddSingleton<ManagedGatewayState>();
        services.AddSingleton<ManagedGatewayActivator>();
        GatewayRuntimeExtensions.AddManagedRuntime(services);
        services.AddHostedService<ManagedGatewayWorker>();
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.Replace(services,
            ServiceDescriptor.Singleton<Storage.IVisitorAccountRepository, ManagedVisitorAccountRepository>());
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.Replace(services,
            ServiceDescriptor.Singleton<IVisitorProviderSource, ManagedVisitorProviderSource>());
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.Replace(services,
            ServiceDescriptor.Singleton<Storage.IVisitorAccountLinkRepository, ManagedVisitorAccountLinkRepository>());
        services.AddHealthChecks().AddCheck<ManagedReadiness>("managed-configuration", tags: ["ready"]);
        return services;
    }
}

/// <summary>
/// Coordinates managed readiness operations for the gateway runtime.
/// </summary>
/// <param name="state">The state included in this managed readiness.</param>
internal sealed class ManagedReadiness(ManagedGatewayState state) : Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck
{
    /// <inheritdoc/>
    public Task<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult> CheckHealthAsync(Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext context, CancellationToken cancellationToken = default)
        => Task.FromResult(state.Ready ? Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy() : Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy("No active managed configuration."));
}

/// <summary>
/// Coordinates managed visitor provider source operations for the gateway runtime.
/// </summary>
internal sealed class ManagedVisitorProviderSource : IVisitorProviderSource
{
    /// <inheritdoc/>
    public Task<VisitorProviderProfiles> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(VisitorProviderProfiles.Empty);
}
