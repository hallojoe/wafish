namespace Wafish.Storage;

public sealed record VisitorIdentity(string Site, string Provider, string Issuer, string Subject);
public sealed record VisitorAccount(string Id, string Site, long Revision);

/// <summary>Website-scoped identity resolution. Implementations must atomically preserve unique provider identities.</summary>
public interface IVisitorAccountRepository
{
    Task<VisitorAccount> ResolveAsync(VisitorIdentity identity, CancellationToken cancellationToken = default);
}

public static class VisitorIdentityRules
{
    public static void Validate(VisitorIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!Origin(identity.Site) || identity.Provider is not { Length: > 0 and <= 64 } ||
            !identity.Provider.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ||
            !Text(identity.Issuer, 2048) || !Uri.TryCreate(identity.Issuer, UriKind.Absolute, out var issuer) || issuer.Scheme != "https" ||
            issuer.UserInfo.Length != 0 || issuer.Query.Length != 0 || issuer.Fragment.Length != 0 || !Text(identity.Subject, 256))
            throw new ArgumentException("Invalid website identity.");
    }
    public static bool Origin(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.UserInfo.Length == 0 && value == uri.GetLeftPart(UriPartial.Authority);
    public static bool AccountId(string value) => value is { Length: 32 } && value.All(char.IsAsciiHexDigit);
    private static bool Text(string value, int maximum) => value is { Length: > 0 } && value.Length <= maximum && !value.Any(char.IsControl);
}
