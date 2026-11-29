using Grpc.Net.Client;
using GatewayGrpc = Wafish.GatewayRegistry.GatewayRegistry;

namespace Wafish.Services;

/// <summary>
/// Creates registration clients for explicitly trusted gRPC endpoints. Implementations own their transports.
/// </summary>
public interface IRegistrationEndpointFactory
{
    /// <summary>
    /// Creates registration endpoint factory from the supplied inputs.
    /// </summary>
    /// <param name="endpoint">The endpoint used for registration endpoint factory.</param>
    GatewayGrpc.GatewayRegistryClient Create(string endpoint);
}

/// <summary>
/// Builds the clients and endpoints used for gateway registration and failover.
/// </summary>
internal sealed class RegistrationEndpointFactory : IRegistrationEndpointFactory, IDisposable
{
    private readonly Dictionary<string, GrpcChannel> _channels = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public GatewayGrpc.GatewayRegistryClient Create(string endpoint)
    {
        lock (_channels)
        {
            if (!_channels.TryGetValue(endpoint, out var channel))
            {
                channel = GrpcChannel.ForAddress(endpoint, new GrpcChannelOptions
                { HttpHandler = new SocketsHttpHandler { EnableMultipleHttp2Connections = true } });
                _channels.Add(endpoint, channel);
            }

            return new(channel);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_channels)
        {
            foreach (var channel in _channels.Values)
            {
                channel.Dispose();
            }

            _channels.Clear();
        }
    }
}
