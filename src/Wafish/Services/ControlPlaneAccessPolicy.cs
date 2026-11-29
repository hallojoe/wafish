using System.Net;
using Wafish.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
namespace Wafish.Services;

/// <summary>
/// Network restrictions shared by every administration transport.
/// </summary>
/// <param name="options">The options that supply settings for control plane access policy.</param>
public sealed class ControlPlaneAccessPolicy(IOptions<ControlPlaneSecurityOptions> options)
{
    /// <summary>
    /// Validates startup before it is used.
    /// </summary>
    /// <param name="anonymous">The anonymous to check before use.</param>
    public void ValidateStartup(bool anonymous)
    {
        if (anonymous && !options.Value.AllowAnonymousLoopback)
        {
            throw new InvalidOperationException("Administration requires authentication. For direct local development only, set Gateway:Security:ControlPlane:AllowAnonymousLoopback=true.");
        }
    }

    /// <summary>
    /// Checks whether the current value is allowed.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="anonymous">The anonymous used for control plane access policy.</param>
    public bool IsAllowed(HttpContext context, bool anonymous)
    {
        var request = context.Request;
        var directLoopback = IsLoopback(context.Connection.RemoteIpAddress) &&
            IsLoopback(context.Connection.LocalIpAddress) && IsLoopbackHost(request.Host.Host) &&
            !request.Headers.Keys.Any(h => h.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) ||
                h.StartsWith("X-Original-", StringComparison.OrdinalIgnoreCase) || h.Equals("Forwarded", StringComparison.OrdinalIgnoreCase));
        if (anonymous && (!options.Value.AllowAnonymousLoopback || !directLoopback))
        {
            return false;
        }

        if (!directLoopback && !request.IsHttps)
        {
            return false;
        }

        if (request.Headers.TryGetValue("Origin", out var origins))
        {
            if (origins.Count != 1 || !Uri.TryCreate(origins[0], UriKind.Absolute, out var origin) ||
                origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0 || origin.UserInfo.Length != 0 ||
                !string.Equals(origin.GetLeftPart(UriPartial.Authority), $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Tests for the loopback condition.
    /// </summary>
    /// <param name="address">The address used for control plane access policy.</param>
    private static bool IsLoopback(IPAddress? address)
        => address != null && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);

    /// <summary>
    /// Tests for the loopback host condition.
    /// </summary>
    /// <param name="host">The host used for control plane access policy.</param>
    private static bool IsLoopbackHost(string host)
        => host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IsLoopback(address));
}
