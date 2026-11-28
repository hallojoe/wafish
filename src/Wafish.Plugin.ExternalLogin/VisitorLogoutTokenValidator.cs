using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Wafish.Plugin.ExternalLogin;

internal sealed record VisitorLogoutToken(string Issuer, string? Subject, string? Session, long IssuedMilliseconds, string TokenId);

internal static class VisitorLogoutTokenValidator
{
    private const string Event = "http://schemas.openid.net/event/backchannel-logout";
    private static readonly string[] Algorithms = ["RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512"];
    internal static async Task<VisitorLogoutToken> ValidateAsync(string token, OpenIdConnectOptions options, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (token.Length is < 20 or > 16384) throw new SecurityTokenException("Invalid logout token.");
        var parts = token.Split('.');
        if (parts.Length != 3 || parts.Any(string.IsNullOrEmpty)) throw new SecurityTokenException("Invalid logout token.");
        using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[1]), new JsonDocumentOptions { MaxDepth = 16 });
        using var header = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[0]), new JsonDocumentOptions { MaxDepth = 16 });
        Unique(payload.RootElement); Unique(header.RootElement);
        if (!header.RootElement.TryGetProperty("alg", out var algorithm) || algorithm.ValueKind != JsonValueKind.String ||
            !Algorithms.Contains(algorithm.GetString(), StringComparer.Ordinal) ||
            options.TokenValidationParameters.ValidAlgorithms is { } configured && !configured.Contains(algorithm.GetString(), StringComparer.Ordinal))
            throw new SecurityTokenException("Invalid logout signing algorithm.");
        if (header.RootElement.TryGetProperty("typ", out var type) && (type.ValueKind != JsonValueKind.String || type.GetString() is not ("JWT" or "logout+jwt")))
            throw new SecurityTokenException("Invalid logout token type.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        for (var attempt = 0; ; attempt++)
        {
            var configuration = options.Configuration ?? (options.ConfigurationManager != null
                ? await options.ConfigurationManager.GetConfigurationAsync(deadline.Token)
                : throw new InvalidOperationException("OIDC discovery is unavailable."));
            var validation = new TokenValidationParameters
            {
                RequireSignedTokens = true, ValidateIssuerSigningKey = true, IssuerSigningKeys = configuration.SigningKeys,
                ValidateIssuer = true, ValidIssuer = configuration.Issuer,
                ValidateAudience = true, ValidAudience = options.ClientId,
                RequireExpirationTime = false, ValidateLifetime = false, ValidAlgorithms = Algorithms
            };
            try
            {
                new JwtSecurityTokenHandler { MapInboundClaims = false, MaximumTokenSizeInBytes = 16384 }.ValidateToken(token, validation, out _);
                break;
            }
            catch (SecurityTokenSignatureKeyNotFoundException) when (attempt == 0 && options.Configuration == null && options.ConfigurationManager != null)
            { options.ConfigurationManager.RequestRefresh(); }
            catch (SecurityTokenSignatureKeyNotFoundException error) when (options.Configuration == null && options.ConfigurationManager != null)
            { throw new HttpRequestException("OIDC signing keys are unavailable.", error); }
        }
        var root = payload.RootElement;
        var issuer = Text(root, "iss", required: true, 2048)!;
        var subject = Text(root, "sub", required: false);
        var sid = Text(root, "sid", required: false);
        var jti = Text(root, "jti", required: true)!;
        if (subject == null && sid == null || root.TryGetProperty("nonce", out _) ||
            !root.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Object ||
            events.EnumerateObject().Count() != 1 || !events.TryGetProperty(Event, out var detail) || detail.ValueKind != JsonValueKind.Object || detail.EnumerateObject().Any())
            throw new SecurityTokenException("Invalid logout token claims.");
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (!root.TryGetProperty("iat", out var issued) || issued.ValueKind != JsonValueKind.Number || !issued.TryGetInt64(out var seconds) || seconds < now - 300 || seconds > now + 60)
            throw new SecurityTokenException("Invalid logout token issue time.");
        if (root.TryGetProperty("exp", out var expiry) && (expiry.ValueKind != JsonValueKind.Number || !expiry.TryGetInt64(out var end) || end <= now - 60 || end <= seconds))
            throw new SecurityTokenException("Expired logout token.");
        return new(issuer, subject, sid, checked(seconds * 1000), jti);
    }
    private static void Unique(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != value.EnumerateObject().Count())
            throw new SecurityTokenException("Ambiguous logout token.");
    }
    private static string? Text(JsonElement value, string name, bool required, int limit = 256)
    {
        if (!value.TryGetProperty(name, out var property))
        {
            if (required) throw new SecurityTokenException("Missing logout claim.");
            return null;
        }
        if (property.ValueKind != JsonValueKind.String || !VisitorSessionIdentity.Value(property.GetString(), limit))
            throw new SecurityTokenException("Invalid logout claim.");
        return property.GetString();
    }
}
