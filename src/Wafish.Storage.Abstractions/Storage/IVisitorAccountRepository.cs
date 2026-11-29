namespace Wafish.Storage;

/// <summary>
/// Groups the values that describe visitor identity.
/// </summary>
/// <param name="Site">The site included in this visitor identity.</param>
/// <param name="Provider">The provider included in this visitor identity.</param>
/// <param name="Issuer">The issuer included in this visitor identity.</param>
/// <param name="Subject">The subject included in this visitor identity.</param>
public sealed record VisitorIdentity(string Site, string Provider, string Issuer, string Subject);
/// <summary>
/// Groups the values that describe visitor account.
/// </summary>
/// <param name="Id">The ID included in this visitor account.</param>
/// <param name="Site">The site included in this visitor account.</param>
/// <param name="Revision">The revision included in this visitor account.</param>
public sealed record VisitorAccount(string Id, string Site, long Revision);

/// <summary>
/// Website-scoped identity resolution. Implementations must atomically preserve unique provider identities.
/// </summary>
public interface IVisitorAccountRepository
{
    /// <summary>
    /// Resolves visitor account using the available inputs.
    /// </summary>
    /// <param name="identity">The identity used for visitor account.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<VisitorAccount> ResolveAsync(VisitorIdentity identity, CancellationToken cancellationToken = default);
}

/// <summary>
/// Coordinates visitor identity rules operations for gateway storage.
/// </summary>
public static class VisitorIdentityRules
{
    /// <summary>
    /// Checks the supplied identity before it is used by visitor identity rules.
    /// </summary>
    /// <param name="identity">The identity to check before use.</param>
    public static void Validate(VisitorIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!Origin(identity.Site) || identity.Provider is not { Length: > 0 and <= 64 } ||
            !identity.Provider.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ||
            !Text(identity.Issuer, 2048) || !Uri.TryCreate(identity.Issuer, UriKind.Absolute, out var issuer) || issuer.Scheme != "https" ||
            issuer.UserInfo.Length != 0 || issuer.Query.Length != 0 || issuer.Fragment.Length != 0 || !Text(identity.Subject, 256))
        {
            throw new ArgumentException("Invalid website identity.");
        }
    }

    /// <summary>
    /// Checks the conditions for origin visitor identity rules.
    /// </summary>
    /// <param name="value">The value used for visitor identity rules.</param>
    public static bool Origin(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.UserInfo.Length == 0 && value == uri.GetLeftPart(UriPartial.Authority);

    /// <summary>
    /// Checks the conditions for account ID.
    /// </summary>
    /// <param name="value">The value used for visitor identity rules.</param>
    public static bool AccountId(string value) => value is { Length: 32 } && value.All(char.IsAsciiHexDigit);

    /// <summary>
    /// Checks the conditions for text visitor identity rules.
    /// </summary>
    /// <param name="value">The value used for visitor identity rules.</param>
    /// <param name="maximum">The maximum value the operation allows.</param>
    private static bool Text(string value, int maximum) => value is { Length: > 0 } && value.Length <= maximum && !value.Any(char.IsControl);
}
