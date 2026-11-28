using Microsoft.AspNetCore.Http;

namespace Wafish.Plugins;

/// <summary>Optional host integration after authentication and before route authorization.</summary>
public interface IGatewayPrincipalTransformer
{
    /// <summary>Applies request-owned rules; returns null on success, or an HTTP rejection status.</summary>
    int? Transform(HttpContext context);
}
