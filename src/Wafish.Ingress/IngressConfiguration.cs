using System.Text.Json.Nodes;

namespace Wafish.Ingress;

/// <summary>Portable configuration for exact-host direct HTTP routing.</summary>
public sealed record IngressConfiguration(long Revision, IReadOnlyList<IngressRoute> Routes);

/// <summary>A hostname and its round-robin HTTP destinations.</summary>
public sealed record IngressRoute(string Id, string Host, IReadOnlyList<Uri> Destinations)
{
    /// <summary>Declares routing ownership for previews; the native compiler forwards to the supplied destinations.</summary>
    public IngressExecutionMode ExecutionMode { get; init; } = IngressExecutionMode.NativeDirect;

    public IngressLoadBalancingPolicy LoadBalancing { get; init; } = IngressLoadBalancingPolicy.RoundRobin;
    public IngressHealthCheck? HealthCheck { get; init; }
}

/// <summary>Distinguishes standalone native applications from traffic that requires Wafish processing.</summary>
public enum IngressExecutionMode
{
    NativeDirect,
    WafishInline
}

/// <summary>Portable balancing policies. The first supported strategy is equal-weight round robin.</summary>
public enum IngressLoadBalancingPolicy
{
    RoundRobin
}

/// <summary>Active GET probe. A healthy response must have the exact expected status.</summary>
public sealed record IngressHealthCheck(string Path = "/health", int IntervalSeconds = 10, int TimeoutSeconds = 3, int ExpectedStatus = 200);

/// <summary>Compiles native configuration without changing infrastructure.</summary>
public interface IIngressCompiler
{
    string Name { get; }
    JsonObject Compile(IngressConfiguration configuration);
}

/// <summary>Rejects ambiguous or unsupported direct-routing configuration.</summary>
public static class IngressValidation
{
    public static void Validate(IngressConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(configuration.Routes);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var route in configuration.Routes)
        {
            ArgumentNullException.ThrowIfNull(route);
            ArgumentNullException.ThrowIfNull(route.Destinations);
            if (string.IsNullOrEmpty(route.Id) || !route.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                throw new ArgumentException("Route IDs must contain only ASCII letters, digits and hyphens.");
            }
            if (!ids.Add(route.Id))
            {
                throw new ArgumentException($"Duplicate route ID: {route.Id}");
            }
            if (string.IsNullOrEmpty(route.Host) || Uri.CheckHostName(route.Host) != UriHostNameType.Dns ||
                route.Host.EndsWith('.') || !route.Host.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '.'))
            {
                throw new ArgumentException($"Invalid DNS hostname: {route.Host}");
            }
            if (!hosts.Add(route.Host))
            {
                throw new ArgumentException($"Duplicate hostname: {route.Host}");
            }
            if (route.Destinations.Count == 0)
            {
                throw new ArgumentException($"Route {route.Id} has no destinations.");
            }
            if (route.LoadBalancing != IngressLoadBalancingPolicy.RoundRobin || !Enum.IsDefined(route.ExecutionMode))
            {
                throw new ArgumentException("Unsupported native routing or balancing policy.");
            }
            if (route.HealthCheck is { } health)
            {
                if (route.ExecutionMode != IngressExecutionMode.NativeDirect ||
                    string.IsNullOrEmpty(health.Path) || !health.Path.StartsWith('/') || health.Path.StartsWith("//", StringComparison.Ordinal) ||
                    health.Path.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.')) ||
                    health.Path.Split('/').Any(segment => segment is "." or "..") ||
                    health.IntervalSeconds is < 2 or > 59 || health.TimeoutSeconds < 1 ||
                    health.TimeoutSeconds >= health.IntervalSeconds || health.ExpectedStatus is < 200 or > 299)
                {
                    throw new ArgumentException("Health checks require a native direct application, an unambiguous relative path, a 2–59 second interval, a shorter positive timeout and an exact 2xx status.");
                }
            }
            foreach (var destination in route.Destinations)
            {
                ArgumentNullException.ThrowIfNull(destination);
                if (!destination.IsAbsoluteUri || destination.Scheme != Uri.UriSchemeHttp ||
                    destination.UserInfo.Length != 0 || destination.AbsolutePath != "/" ||
                    destination.Query.Length != 0 || destination.Fragment.Length != 0 ||
                    destination.Host.Length == 0 || destination.Port <= 0)
                {
                    throw new ArgumentException("Only absolute HTTP origin URLs without credentials, paths, queries or fragments are supported.");
                }
            }
        }
    }
}
