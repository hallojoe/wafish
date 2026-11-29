using System.Security.Cryptography;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Wafish.GatewayRegistry;
using Wafish.Models;

namespace Wafish.Services;

/// <summary>
/// Local registration state. Health probes read it without contacting the gateway.
/// </summary>
/// <param name="Registered">The registered included in this registration readiness.</param>
/// <param name="Draining">The draining included in this registration readiness.</param>
/// <param name="Ready">The ready included in this registration readiness.</param>
/// <param name="LeaseExpiresAt">The lease expires at included in this registration readiness.</param>
/// <param name="LastSuccessAt">The last success at included in this registration readiness.</param>
/// <param name="Status">The status included in this registration readiness.</param>
public sealed record RegistrationReadiness(bool Registered, bool Draining, bool Ready, DateTimeOffset? LeaseExpiresAt, DateTimeOffset? LastSuccessAt, string Status);

/// <summary>
/// Exposes registration readiness so the service can report its current state.
/// </summary>
public interface IRegistrationStatusSource
{
    /// <summary>
    /// Returns registration status for the current operation.
    /// </summary>
    RegistrationReadiness GetRegistrationStatus();
}

public partial class GatewayAutoRegistrationClient : IRegistrationStatusSource
{
    private readonly string _leaseToken = RandomNumberGenerator.GetHexString(64);
    private RegistrationLease? _lease;
    private RegistrationReadiness _readiness = new(false, false, false, null, null, "NotRegistered");
    private TimeProvider RegistrationClock => _serviceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
    internal int? LeaseRenewalSeconds => Volatile.Read(ref _lease)?.RenewalSeconds;

    /// <inheritdoc/>
    public RegistrationReadiness GetRegistrationStatus()
    {
        var state = Volatile.Read(ref _readiness);
        var lease = Volatile.Read(ref _lease);
        var valid = lease is null || RegistrationClock.GetUtcNow().ToUnixTimeMilliseconds() < lease.ExpiresAt + lease.GraceSeconds * 1000L;
        return state with { Ready = state.Registered && !state.Draining && valid };
    }

    /// <summary>
    /// Registers result so callers can use it.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    public async Task<RegistrationResult> RegisterResultAsync(CancellationToken ct = default)
    {
        await _registrationOperations.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            var result = await RegisterOrderedAsync(ct).ConfigureAwait(false);
            ObserveRegistration(result.Success, result.Success ? "Registered" : "RegistrationFailed");
            return result;
        }
        finally
        {
            _registrationOperations.Release();
        }
    }

    /// <summary>
    /// Removes the registration for result.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    public async Task<RegistrationResult> UnregisterResultAsync(CancellationToken ct = default)
    {
        await _registrationOperations.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            if (_options.RegistrationEndpoints.Count > 0 && !_endpointMayOwnRegistration)
            {
                return new(false, RegistrationStatus.NotFound, "No endpoint owns this registration.");
            }

            Volatile.Write(ref _readiness, _readiness with { Registered = false, Ready = false, Draining = true, Status = "Unregistering" });
            var result = await UnregisterCoreAsync(ct).ConfigureAwait(false);
            if (result.Success || result.Status == RegistrationStatus.NotFound)
            {
                ClearEndpointOwnership();
                ObserveRegistration(false, "Unregistered");
            }

            return result;
        }
        finally
        {
            _registrationOperations.Release();
        }
    }

    /// <summary>
    /// Checks the conditions for heartbeat gateway auto registration client.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    public async Task<bool> HeartbeatAsync(CancellationToken ct = default)
    {
        await _registrationOperations.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            if (_options.RegistrationEndpoints.Count > 0 && !_endpointMayOwnRegistration)
            {
                return false;
            }

            var success = await HeartbeatCoreAsync(ct).ConfigureAwait(false);
            ObserveRegistration(success, success ? "Registered" : "HeartbeatFailed");
            return success;
        }
        finally
        {
            _registrationOperations.Release();
        }
    }

    /// <summary>
    /// Stops new routing to this leased instance. Existing forwarded requests may finish.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    public async Task<bool> DrainAsync(CancellationToken ct = default)
    {
        await _registrationOperations.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            return await DrainCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _registrationOperations.Release();
        }
    }

    /// <summary>
    /// Checks the conditions for drain core.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    private async Task<bool> DrainCoreAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref _lease) is null)
        {
            return false;
        }

        try
        {
            var response = await GrpcClient.HeartbeatAsync(new HeartbeatRequest
            {
                ServiceId = RegistrationOptionsResolver.GetRouteName(_options),
                InstanceId = _options.InstanceId ?? "",
                LeaseToken = _leaseToken,
                Drain = true
            }, BuildGrpcCallOptions(ct)).ConfigureAwait(false);
            if (response.Success)
            {
                Volatile.Write(ref _lease, response.Lease?.Clone());
                ObserveRegistration(true, "Draining");
            }

            return response.Success;
        }
        catch (RpcException)
        {
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    /// <summary>
    /// Handles observe registration.
    /// </summary>
    /// <param name="success">The success used for gateway auto registration client.</param>
    /// <param name="status">The status used for gateway auto registration client.</param>
    private void ObserveRegistration(bool success, string status)
    {
        var previous = Volatile.Read(ref _readiness);
        var lease = Volatile.Read(ref _lease);
        Volatile.Write(ref _readiness, new(success || lease is not null && previous.Registered,
            lease?.Draining == true, false, lease is null ? null : DateTimeOffset.FromUnixTimeMilliseconds(lease.ExpiresAt),
            success ? RegistrationClock.GetUtcNow() : previous.LastSuccessAt, status));
    }
}
