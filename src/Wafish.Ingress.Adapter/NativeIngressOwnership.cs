using Wafish.Services;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Ingress.Adapter;

/// <summary>Combines independent native applications with Wafish-owned host projections.</summary>
/// <remarks>Direct applications have explicitly opted out of Wafish's request processing. Never derive them from YARP routes.</remarks>
public sealed class NativeIngressOwnership
{
    private readonly IngressRoute[] _direct;
    private readonly HashSet<string> _reservedHosts;

    public NativeIngressOwnership(IReadOnlyCollection<IngressRoute> directApplications)
    {
        ArgumentNullException.ThrowIfNull(directApplications);
        IngressValidation.Validate(new IngressConfiguration(0, directApplications.ToArray()));
        _direct = directApplications.Select(route => route with
        {
            Host = route.Host.ToLowerInvariant(),
            Destinations = Array.AsReadOnly(route.Destinations.ToArray()),
            ExecutionMode = IngressExecutionMode.NativeDirect
        }).OrderBy(route => route.Host, StringComparer.Ordinal).ToArray();
        _reservedHosts = _direct.Select(route => route.Host).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>All host-approved applications, including currently disabled applications.</summary>
    public IReadOnlyList<IngressRoute> Applications => Array.AsReadOnly(_direct);

    /// <summary>Rejects any Wafish route that could claim a separately owned native hostname.</summary>
    public void ValidateGatewayRoutes(IEnumerable<RouteConfig> routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        if (_reservedHosts.Count == 0)
        {
            return;
        }

        foreach (var route in routes)
        {
            // Path, method and headers cannot establish exclusive hostname ownership.
            // Reject wildcard, hostless or ambiguous host patterns rather than infer equivalent semantics.
            if (route.Match.Hosts is not { Count: > 0 } hosts)
            {
                throw new ArgumentException($"Wafish route '{route.RouteId}' must declare exact hosts when native direct applications exist.");
            }
            foreach (var host in hosts)
            {
                if (string.IsNullOrEmpty(host) || Uri.CheckHostName(host) != UriHostNameType.Dns ||
                    host.EndsWith('.') || !host.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '.'))
                {
                    throw new ArgumentException($"Wafish route '{route.RouteId}' has a host pattern that cannot prove exclusive ownership.");
                }
                if (_reservedHosts.Contains(host))
                {
                    throw new ArgumentException($"Wafish route '{route.RouteId}' overlaps a separately owned native hostname.");
                }
            }
        }
    }

    /// <summary>Builds a hybrid configuration without copying any Wafish cluster destination into direct routing.</summary>
    public IngressConfiguration Project(GatewaySnapshot snapshot, IReadOnlyCollection<string> approvedHosts, Uri proxyOrigin,
        IReadOnlyCollection<string>? enabledIds = null)
    {
        ValidateGatewayRoutes(snapshot.Routes);
        if (approvedHosts.Any(host => _reservedHosts.Contains(host)))
        {
            throw new ArgumentException("A hostname cannot be approved for both native and Wafish ownership.");
        }

        var inline = GatewayIngressPreview.Project(snapshot, approvedHosts, proxyOrigin);
        var result = inline with
        {
            Routes = inline.Routes.Concat(enabledIds is null ? _direct : _direct.Where(route => enabledIds.Contains(route.Id, StringComparer.Ordinal))).OrderBy(route => route.Host, StringComparer.Ordinal).ToArray()
        };
        IngressValidation.Validate(result);
        return result;
    }
}
