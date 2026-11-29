using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Wafish.Models;
using Wafish.Services.ProxyConfigHealth;
using Wafish.Storage;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Services;

/// <summary>
/// Lease timing negotiated by the gateway. Tokens are never included in stored configuration.
/// </summary>
/// <param name="ExpiresAt">The expires at included in this instance registration lease.</param>
/// <param name="RenewalSeconds">The renewal in seconds.</param>
/// <param name="GraceSeconds">The grace in seconds.</param>
/// <param name="Draining">The draining included in this instance registration lease.</param>
public sealed record InstanceRegistrationLease(DateTimeOffset ExpiresAt, int RenewalSeconds, int GraceSeconds, bool Draining);
/// <summary>
/// Reports the active and persisted configuration versions so callers can detect a gap.
/// </summary>
/// <param name="ActiveVersion">The active version included in this configuration revisions.</param>
/// <param name="PersistedVersion">The persisted version included in this configuration revisions.</param>
public sealed record ConfigurationRevisions(long ActiveVersion, long PersistedVersion);
/// <summary>
/// Reports the outcome of a registration operation and its lease details.
/// </summary>
/// <param name="Outcome">The outcome included in this registration lease result.</param>
/// <param name="Lease">The lease included in this registration lease result.</param>
public sealed record RegistrationLeaseResult(RouteOperationResult Outcome, InstanceRegistrationLease? Lease);

public partial class DynamicYarpConfigService
{
    private readonly TimeProvider _leaseClock = TimeProvider.System;
    private const string LeaseHash = "wafish.registration.lease-hash";
    private const string LeaseExpiry = "wafish.registration.lease-expiry";
    private const string LeaseDuration = "wafish.registration.lease-duration";
    internal const string LeaseDrain = "wafish.registration.draining";
    private const int LeaseGraceSeconds = 30;

    /// <summary>
    /// Holds the registration token and the renewal interval for a leased backend instance.
    /// </summary>
    /// <param name="Token">The token included in this lease registration.</param>
    /// <param name="Seconds">The seconds included in this lease registration.</param>
    private sealed record LeaseRegistration(string Token, int Seconds);

    /// <summary>
    /// Creates an instance of <see cref="DynamicYarpConfigService"/> with the supplied inputs.
    /// </summary>
    /// <param name="configProvider">The config provider used for dynamic YARP config.</param>
    /// <param name="snapshots">The snapshots used for dynamic YARP config.</param>
    /// <param name="auditLog">The audit log used for dynamic YARP config.</param>
    /// <param name="loggerFactory">The logger used to record events and failures.</param>
    /// <param name="snapshotCompiler">The snapshot compiler used for dynamic YARP config.</param>
    /// <param name="snapshotPublisher">The snapshot publisher used for dynamic YARP config.</param>
    /// <param name="configValidator">The config validator used for dynamic YARP config.</param>
    /// <param name="errorStore">The error store used for dynamic YARP config.</param>
    /// <param name="clock">The clock used to measure time and schedule delays.</param>
    public DynamicYarpConfigService(WafishProxyConfigProvider configProvider, IConfigurationSnapshotRepository snapshots,
        IConfigChangeAuditLog auditLog, ILoggerFactory loggerFactory, IGatewaySnapshotCompiler snapshotCompiler,
        IGatewaySnapshotPublisher snapshotPublisher, IConfigValidator configValidator, IProxyConfigErrorStore errorStore, TimeProvider clock)
        : this(configProvider, snapshots, auditLog, loggerFactory, snapshotCompiler, snapshotPublisher, configValidator, errorStore) => _leaseClock = clock;

    /// <summary>
    /// Registers leased instance so callers can use it.
    /// </summary>
    /// <param name="serviceId">The service ID used for dynamic YARP config.</param>
    /// <param name="instanceId">The ID that identifies the service instance.</param>
    /// <param name="cluster">The YARP cluster configuration used for this operation.</param>
    /// <param name="routes">The routes used for dynamic YARP config.</param>
    /// <param name="leaseToken">The lease token used for dynamic YARP config.</param>
    /// <param name="durationSeconds">The duration in seconds.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public async Task<RegistrationLeaseResult> RegisterLeasedInstanceAsync(string serviceId, string instanceId,
        ClusterConfig cluster, IReadOnlyList<RouteConfig> routes, string leaseToken, int durationSeconds = 60, CancellationToken cancellationToken = default)
    {
        if (leaseToken is null || leaseToken.Length is < 32 or > 128 || !leaseToken.All(char.IsAsciiHexDigit) || durationSeconds is < 15 or > 3600)
        {
            return new(new(false, "A lease requires a 32–128 digit hexadecimal credential and a duration of 15–3600 seconds."), null);
        }

        var outcome = await RegisterInstanceCoreAsync(serviceId, instanceId, cluster, routes, new(leaseToken, durationSeconds), cancellationToken);
        return new(outcome, outcome.Success ? ReadLease(serviceId, instanceId) : null);
    }

    /// <summary>
    /// Returns revision numbers without copying configuration or secrets.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    public async Task<ConfigurationRevisions> GetRevisionsAsync(CancellationToken cancellationToken = default)
    {
        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            return new(_state.Version, _state.PersistedVersion);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <summary>
    /// Checks for the presence of leased service.
    /// </summary>
    /// <param name="serviceId">The service ID used for dynamic YARP config.</param>
    public bool HasLeasedService(string serviceId) => _state.Config.Clusters.SelectMany(c => c.Config.Destinations?.Values ?? [])
        .Any(d => OwnedBy(d.Metadata, serviceId) && HasLease(d));

    /// <summary>
    /// Tests for the leased instance condition.
    /// </summary>
    /// <param name="serviceId">The service ID used for dynamic YARP config.</param>
    /// <param name="instanceId">The ID that identifies the service instance.</param>
    public bool IsLeasedInstance(string serviceId, string instanceId) => _state.Config.Clusters.SelectMany(c => c.Config.Destinations?.Values ?? [])
        .Any(d => OwnedBy(d.Metadata, serviceId, instanceId) && HasLease(d));

    /// <summary>
    /// Extends the registration lease for a backend instance.
    /// </summary>
    /// <param name="serviceId">The service ID used for dynamic YARP config.</param>
    /// <param name="instanceId">The ID that identifies the service instance.</param>
    /// <param name="token">The token used for dynamic YARP config.</param>
    /// <param name="drain">The drain used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public async Task<RegistrationLeaseResult> RenewInstanceLeaseAsync(string serviceId, string instanceId, string token,
        bool drain = false, CancellationToken cancellationToken = default)
    {
        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            using var mutation = BeginMutation(cancellationToken);
            var cluster = mutation.Config.Clusters.FirstOrDefault(c => c.Config.Destinations?.Values.Any(d => OwnedBy(d.Metadata, serviceId, instanceId)) == true);
            var owned = cluster?.Config.Destinations?.Values.FirstOrDefault(d => OwnedBy(d.Metadata, serviceId, instanceId));
            if (owned is null || !HasLease(owned) || !LeaseMatches(owned, token) || LeaseExpired(owned))
            {
                return new(new(false, "The instance lease is absent, expired, or owned by another registration."), null);
            }

            var seconds = int.Parse(owned.Metadata![LeaseDuration], CultureInfo.InvariantCulture);
            var metadata = CreateLeaseMetadata(new(token, seconds));
            var draining = drain || IsDraining(owned);
            if (draining)
            {
                metadata[LeaseDrain] = "true";
            }

            cluster!.Config = cluster.Config with
            {
                Destinations = cluster.Config.Destinations!.ToDictionary(p => p.Key,
                p => OwnedBy(p.Value.Metadata, serviceId, instanceId) ? p.Value with { Metadata = WithOwner(metadata, serviceId, instanceId) } : p.Value)
            };
            if (drain)
            {
                _auditLog.RecordSuccess("DrainInstance", serviceId, instanceId);
            }

            var outcome = await mutation.CommitAsync(drain ? "DrainInstance" : "RenewInstanceLease", serviceId);
            return new(outcome, outcome.Success ? ToLease(metadata) : null);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <summary>
    /// Removes expired leased destinations atomically. Legacy registrations are unaffected.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public async Task<RouteOperationResult> ExpireInstanceLeasesAsync(CancellationToken cancellationToken = default)
    {
        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            if (!_state.Config.Clusters.Any(c => c.Config.Destinations?.Values.Any(d => HasLease(d) && LeaseExpired(d)) == true))
            {
                return new(true, "No leases expired.") { ActiveVersion = _state.Version, PersistedVersion = _state.PersistedVersion };
            }

            using var mutation = BeginMutation(cancellationToken);
            var removed = 0;

            foreach (var cluster in mutation.Config.Clusters.Where(c => c.Source == "grpc").ToArray())
            {
                var destinations = cluster.Config.Destinations;
                if (destinations is null)
                {
                    continue;
                }

                var remaining = destinations.Where(p => !HasLease(p.Value) || !LeaseExpired(p.Value)).ToDictionary(p => p.Key, p => p.Value);
                removed += destinations.Count - remaining.Count;
                if (remaining.Count == destinations.Count)
                {
                    continue;
                }

                cluster.Config = cluster.Config with { Destinations = remaining };
                if (remaining.Count == 0)
                {
                    mutation.Config.Routes.RemoveAll(r => r.Source == "grpc" && r.Config.ClusterId == cluster.Config.ClusterId);
                    if (!mutation.Config.Routes.Any(r => r.Config.ClusterId == cluster.Config.ClusterId))
                    {
                        mutation.Config.Clusters.Remove(cluster);
                    }
                }
            }

            if (removed == 0)
            {
                return new(true, "No leases expired.") { ActiveVersion = _state.Version, PersistedVersion = _state.PersistedVersion };
            }

            _auditLog.RecordSuccess("ExpireInstanceLeases", "registration", after: new { removed });
            return await mutation.CommitAsync("ExpireInstanceLeases");
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <summary>
    /// Creates lease metadata from the supplied inputs.
    /// </summary>
    /// <param name="lease">The lease used for dynamic YARP config.</param>
    private Dictionary<string, string> CreateLeaseMetadata(LeaseRegistration lease) => new()
    {
        [LeaseHash] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lease.Token))),
        [LeaseExpiry] = _leaseClock.GetUtcNow().AddSeconds(lease.Seconds).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
        [LeaseDuration] = lease.Seconds.ToString(CultureInfo.InvariantCulture)
    };

    /// <summary>
    /// Copies destination metadata and records the service and instance that own the registration.
    /// </summary>
    /// <param name="metadata">The destination metadata to retain.</param>
    /// <param name="service">The service name that owns the registration.</param>
    /// <param name="instance">The instance ID that owns the registration.</param>
    private static Dictionary<string, string> WithOwner(IReadOnlyDictionary<string, string>? metadata, string service, string instance)
    {
        var result = metadata?.ToDictionary(p => p.Key, p => p.Value) ?? [];
        result[RegistrationServiceKey] = service;
        result[RegistrationInstanceKey] = instance;
        return result;
    }

    /// <summary>
    /// Checks whether the destination has registration lease metadata.
    /// </summary>
    /// <param name="destination">The destination used for dynamic YARP config.</param>
    internal static bool HasLease(DestinationConfig destination) => destination.Metadata?.ContainsKey(LeaseHash) == true;

    /// <summary>
    /// Checks whether the current value is draining.
    /// </summary>
    /// <param name="destination">The destination used for dynamic YARP config.</param>
    internal static bool IsDraining(DestinationConfig destination) => destination.Metadata?.GetValueOrDefault(LeaseDrain) == "true";

    /// <summary>
    /// Checks the conditions for lease expired.
    /// </summary>
    /// <param name="destination">The destination used for dynamic YARP config.</param>
    private bool LeaseExpired(DestinationConfig destination) => !long.TryParse(destination.Metadata?.GetValueOrDefault(LeaseExpiry), CultureInfo.InvariantCulture, out var expiry)
        || _leaseClock.GetUtcNow().ToUnixTimeMilliseconds() - LeaseGraceSeconds * 1000L >= expiry;

    /// <summary>
    /// Checks the conditions for lease matches.
    /// </summary>
    /// <param name="destination">The destination used for dynamic YARP config.</param>
    /// <param name="token">The token used for dynamic YARP config.</param>
    private static bool LeaseMatches(DestinationConfig destination, string? token)
    {
        if (token is null || token.Length is < 32 or > 128)
        {
            return false;
        }

        var expected = destination.Metadata?.GetValueOrDefault(LeaseHash) ?? "";
        var actual = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual));
    }

    /// <summary>
    /// Reads lease for the current operation.
    /// </summary>
    /// <param name="service">The service name that owns the registration.</param>
    /// <param name="instance">The instance ID that owns the registration.</param>
    private InstanceRegistrationLease? ReadLease(string service, string instance)
    {
        var owned = _state.Config.Clusters.SelectMany(c => c.Config.Destinations?.Values ?? []).FirstOrDefault(d => OwnedBy(d.Metadata, service, instance) && HasLease(d));
        return owned is null ? null : ToLease(owned.Metadata!);
    }

    /// <summary>
    /// Converts the supplied data to lease.
    /// </summary>
    /// <param name="metadata">The destination metadata to retain.</param>
    private static InstanceRegistrationLease ToLease(IReadOnlyDictionary<string, string> metadata) => new(
        DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(metadata[LeaseExpiry], CultureInfo.InvariantCulture)),
        Math.Max(5, int.Parse(metadata[LeaseDuration], CultureInfo.InvariantCulture) / 3), LeaseGraceSeconds,
        metadata.GetValueOrDefault(LeaseDrain) == "true");
}
