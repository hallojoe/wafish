using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Wafish.Dashboard.Infrastructure.Auth;

// This value is set only after administration authentication succeeds. Actor labels are not identity proofs.
/// <summary>
/// Provides the stable user identity used to scope administration data.
/// </summary>
internal static class DashboardUserIdentity
{
    private static readonly object Key = new();

    /// <summary>
    /// Handles owner dashboard user identity.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    public static string? Owner(HttpContext context) => context.Items[Key] as string;

    /// <summary>
    /// Clears the current dashboard user identity state.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    public static void Clear(HttpContext context) => context.Items.Remove(Key);

    /// <summary>
    /// Handles account dashboard user identity.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="scheme">The scheme used for dashboard user identity.</param>
    /// <param name="subject">The subject used for dashboard user identity.</param>
    public static void Account(HttpContext context, string scheme, string? subject)
    {
        if (Valid(subject))
        {
            Set(context, ["account-v1", scheme, subject!]);
        }
    }

    /// <summary>
    /// Handles principal dashboard user identity.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    public static void Principal(HttpContext context)
    {
        var identities = context.User.Identities.Where(identity => identity.IsAuthenticated).ToArray();
        if (identities.Length != 1 || !Valid(identities[0].AuthenticationType))
        {
            return;
        }

        var subjects = identities[0].Claims.Where(claim => claim.Type is ClaimTypes.NameIdentifier or "sub").ToArray();
        if (subjects.Length != 1 || !Valid(subjects[0].Value) || !Valid(subjects[0].Issuer) || !Valid(subjects[0].OriginalIssuer))
        {
            return;
        }

        Set(context, ["principal-v1", identities[0].AuthenticationType!, subjects[0].Type, subjects[0].Issuer, subjects[0].OriginalIssuer, subjects[0].Value]);
    }

    /// <summary>
    /// Checks the conditions for valid dashboard user identity.
    /// </summary>
    /// <param name="value">The value used for dashboard user identity.</param>
    private static bool Valid(string? value) => value is { Length: >= 1 and <= 256 } && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

    /// <summary>
    /// Sets dashboard user identity for subsequent operations.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="parts">The parts used for dashboard user identity.</param>
    private static void Set(HttpContext context, string[] parts) =>
        context.Items[Key] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts))));
}
