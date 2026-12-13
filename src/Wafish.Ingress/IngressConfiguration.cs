using System.Text.Json.Nodes;

namespace Wafish.Ingress;

/// <summary>Portable configuration for exact-host direct HTTP routing.</summary>
public sealed record IngressConfiguration(long Revision, IReadOnlyList<IngressRoute> Routes);

/// <summary>A hostname and its round-robin HTTP destinations.</summary>
public sealed record IngressRoute(string Id, string Host, IReadOnlyList<Uri> Destinations)
{
    /// <summary>Declares routing ownership for previews; the native compiler forwards to the supplied destinations.</summary>
    public IngressExecutionMode ExecutionMode { get; init; } = IngressExecutionMode.NativeDirect;
}

/// <summary>Distinguishes standalone native applications from traffic that requires Wafish processing.</summary>
public enum IngressExecutionMode
{
    NativeDirect,
    WafishInline
}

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
