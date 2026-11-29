using Microsoft.AspNetCore.Http;

namespace Wafish.Plugins;

/// <summary>
/// Optional host integration after authentication and before route authorization.
/// </summary>
public interface IGatewayPrincipalTransformer
{
    /// <summary>
    /// Applies request-owned rules; returns null on success, or an HTTP rejection status.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    int? Transform(HttpContext context);
}
