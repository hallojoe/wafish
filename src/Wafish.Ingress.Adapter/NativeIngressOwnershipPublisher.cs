using Wafish.Services;

namespace Wafish.Ingress.Adapter;

/// <summary>Final publication guard for hosts with exclusive native application ownership.</summary>
public sealed class NativeIngressOwnershipPublisher(NativeIngressOwnership ownership) : IGatewaySnapshotPublisher
{
    private readonly GatewaySnapshotPublisher _inner = new();

    public GatewaySnapshot Current => _inner.Current;

    public GatewaySnapshot Publish(GatewaySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ownership.ValidateGatewayRoutes(snapshot.Routes);
        return _inner.Publish(snapshot);
    }
}
