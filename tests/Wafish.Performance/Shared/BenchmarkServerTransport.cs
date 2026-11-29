using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Wafish.Performance;

/// <summary>
/// Coordinates benchmark server transport operations for the test host.
/// </summary>
internal static class BenchmarkServerTransport
{
    /// <summary>
    /// Configures benchmark listener for the host.
    /// </summary>
    /// <param name="host">The host extended by this method.</param>
    /// <param name="address">The address used for benchmark server transport.</param>
    /// <param name="transport">The transport used for benchmark server transport.</param>
    public static void ConfigureBenchmarkListener(this IWebHostBuilder host, Uri address, BenchmarkTransport transport)
    {
        var ip = address.Host == "localhost" ? IPAddress.Loopback : IPAddress.Parse(address.Host.Trim('[', ']'));
        if (!IPAddress.IsLoopback(ip))
        {
            throw new ArgumentException("Benchmark listeners must use loopback.");
        }

        var certificate = transport.Tls ? transport.Certificate : null;
        host.ConfigureKestrel(options => options.Listen(ip, address.Port, listener =>
        {
            listener.Protocols = transport.Version.Major == 2 ? HttpProtocols.Http2 : HttpProtocols.Http1;
            if (certificate is not null)
            {
                listener.UseHttps(certificate);
            }
        }));
    }
}
