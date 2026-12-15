using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Wafish.Services;

namespace Wafish.Ingress.Adapter;

/// <summary>Projects active gateway hostnames into a native ingress preview without bypassing YARP or its policies.</summary>
/// <remarks>The origin must be a dedicated proxy-only Wafish HTTP listener. This class never deploys configuration.</remarks>
public sealed class GatewayIngressPreview(IGatewaySnapshotPublisher snapshots)
{
    /// <summary>Compiles a preview from one captured immutable snapshot.</summary>
    public JsonObject Compile(IIngressCompiler compiler, IReadOnlyCollection<string> approvedHosts, Uri proxyOrigin)
    {
        ArgumentNullException.ThrowIfNull(compiler);
        return compiler.Compile(Project(snapshots.Current, approvedHosts, proxyOrigin));
    }

    /// <summary>Projects explicitly approved exact hosts; all path matching and plugins remain in Wafish.</summary>
    public static IngressConfiguration Project(GatewaySnapshot snapshot, IReadOnlyCollection<string> approvedHosts, Uri proxyOrigin)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(approvedHosts);
        ArgumentNullException.ThrowIfNull(proxyOrigin);

        // Validate every requested hostname and the origin even when the snapshot has no routes.
        var candidates = approvedHosts.Select(host =>
        {
            ArgumentNullException.ThrowIfNull(host);
            var normalized = host.ToLowerInvariant();
            var id = "host-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
            return new IngressRoute(id, normalized, [proxyOrigin]) { ExecutionMode = IngressExecutionMode.WafishInline };
        }).ToArray();
        IngressValidation.Validate(new IngressConfiguration(snapshot.Version, candidates));
        IngressValidation.Validate(new IngressConfiguration(snapshot.Version, [new IngressRoute("origin-check", "validation.localhost", [proxyOrigin])]));

        var configuredHosts = snapshot.Routes
            .SelectMany(route => route.Match.Hosts ?? Array.Empty<string>())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var routes = candidates
            .Where(route => configuredHosts.Contains(route.Host))
            .OrderBy(route => route.Host, StringComparer.Ordinal)
            .ToArray();

        return new IngressConfiguration(snapshot.Version, routes);
    }
}
