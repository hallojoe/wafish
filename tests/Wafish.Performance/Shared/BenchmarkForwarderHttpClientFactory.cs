using Yarp.ReverseProxy.Forwarder;

namespace Wafish.Performance;

/// <summary>
/// Creates benchmark forwarder HTTP client instances for callers.
/// </summary>
/// <param name="transport">The transport included in this benchmark forwarder HTTP client factory.</param>
internal sealed class BenchmarkForwarderHttpClientFactory(BenchmarkTransport transport) : ForwarderHttpClientFactory
{
    /// <summary>
    /// Configures handler for the host.
    /// </summary>
    /// <param name="context">The context used for benchmark forwarder HTTP client factory.</param>
    /// <param name="handler">The handler used for benchmark forwarder HTTP client factory.</param>
    protected override void ConfigureHandler(ForwarderHttpClientContext context, SocketsHttpHandler handler)
    {
        base.ConfigureHandler(context, handler);
        transport.ConfigureHandler(handler);
    }
}
