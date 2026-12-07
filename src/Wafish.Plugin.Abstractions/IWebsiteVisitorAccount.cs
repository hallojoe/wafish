using Microsoft.AspNetCore.Http;

namespace Wafish.Plugins;

/// <summary>
/// Verifies the current website session and its request proof before a visitor account mutation.
/// </summary>
public interface IWebsiteVisitorAccount
{
    /// <summary>
    /// Returns the website account ID when the session and its CSRF proof are valid.
    /// </summary>
    /// <param name="context">The visitor's current HTTP request.</param>
    Task<string?> AuthorizeChangeAsync(HttpContext context);
}
