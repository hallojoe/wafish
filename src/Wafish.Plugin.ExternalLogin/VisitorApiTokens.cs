using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Wafish.Storage;

namespace Wafish.Plugin.ExternalLogin;

public enum VisitorApiTokenMode { ProviderForwarding, WafishIssued }
public sealed class VisitorApiTokenOptions
{
    public string SigningKeyReference { get; set; } = "";
    public string[] VerificationKeyReferences { get; set; } = [];
    public int LifetimeSeconds { get; set; } = 300;
}

internal static class VisitorAccounts
{
    internal const string AccountKey = ".wafish-account";
    internal const string AccountSiteKey = ".wafish-account-site";
    internal const string AuthenticatedKey = ".wafish-authenticated-at";
    internal static bool Required(ExternalLoginSite site) => site.ApiTargets.Any(t => t.TokenMode == VisitorApiTokenMode.WafishIssued);
    internal static async Task AssignAsync(TicketReceivedContext context, ExternalLoginCatalog catalog, ExternalLoginSite site)
    {
        if (!Required(site)) return;
        try
        {
            var clock = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
            var identity = VisitorSessionIdentity.FromTicket(new(context.Principal!, context.Properties!, context.Scheme.Name), catalog, clock);
            var account = await context.HttpContext.RequestServices.GetRequiredService<IVisitorAccountRepository>()
                .ResolveAsync(new(site.Origin, identity.Provider, identity.Issuer, identity.Subject), context.HttpContext.RequestAborted);
            if (!VisitorIdentityRules.AccountId(account.Id) || account.Site != site.Origin) throw new InvalidOperationException("Invalid resolved account.");
            context.Properties!.Items[AccountKey] = account.Id;
            context.Properties.Items[AccountSiteKey] = site.Origin;
            context.Properties.Items[AuthenticatedKey] = clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or System.Data.Common.DbException or TimeoutException ||
            error is OperationCanceledException && !context.HttpContext.RequestAborted.IsCancellationRequested)
        {
            context.HandleResponse(); context.Response.StatusCode = 503;
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsync("Account service unavailable. Start a new login later.");
        }
    }
}

/// <summary>RS256 tokens remain inside the proxy. Verification keys survive rotations for the maximum token lifetime.</summary>
public sealed class VisitorApiTokenIssuer(IConfiguration configuration, TimeProvider clock)
{
    private sealed record PublicKey(string Kid, string Modulus, string Exponent, DateTimeOffset RetainUntil);
    private readonly object _gate = new();
    private readonly Dictionary<string, Dictionary<string, PublicKey>> _sites = new(StringComparer.Ordinal);
    public static string Issuer(ExternalLoginSite site) => site.Origin + "/_wafish/auth";
    public string Issue(ExternalLoginSite site, ExternalLoginApiTarget target, string account)
    {
        if (!VisitorIdentityRules.AccountId(account) || target.TokenMode != VisitorApiTokenMode.WafishIssued || !site.ApiTargets.Contains(target))
            throw new InvalidOperationException("Invalid application token request.");
        using var key = Load(site.ApiTokens?.SigningKeyReference ?? "", true);
        var kid = Remember(site, key);
        var now = clock.GetUtcNow();
        var token = new JwtSecurityToken(Issuer(site), target.Audience,
            [new("sub", account), new("jti", Guid.NewGuid().ToString("N")), new("scope", string.Join(' ', target.RequiredScopes)),
             new("iat", now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), System.Security.Claims.ClaimValueTypes.Integer64)],
            now.UtcDateTime, now.AddSeconds(site.ApiTokens!.LifetimeSeconds).UtcDateTime,
            new SigningCredentials(new RsaSecurityKey(key) { KeyId = kid, CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false } }, SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
    public object Jwks(ExternalLoginSite site)
    {
        using var current = Load(site.ApiTokens?.SigningKeyReference ?? "", true);
        Remember(site, current);
        foreach (var reference in site.ApiTokens!.VerificationKeyReferences)
        { using var key = Load(reference, false); Remember(site, key); }
        lock (_gate)
            return new { keys = _sites[site.Origin].Values.Where(k => k.RetainUntil > clock.GetUtcNow()).Select(k =>
                new { kty = "RSA", use = "sig", alg = "RS256", kid = k.Kid, n = k.Modulus, e = k.Exponent }).ToArray() };
    }
    private RSA Load(string reference, bool requirePrivate)
    {
        var pem = configuration[reference];
        if (pem is not { Length: > 0 and <= 32768 }) throw new InvalidOperationException("Missing application signing key reference.");
        var key = RSA.Create();
        try
        {
            key.ImportFromPem(pem);
            if (key.KeySize is < 2048 or > 8192) throw new InvalidOperationException("Application signing keys require RSA 2048–8192.");
            if (requirePrivate) key.ExportParameters(true);
            return key;
        }
        catch { key.Dispose(); throw new InvalidOperationException("Invalid application signing key."); }
    }
    private string Remember(ExternalLoginSite site, RSA rsa)
    {
        var parameters = rsa.ExportParameters(false);
        var kid = Base64UrlEncoder.Encode(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()));
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            if (!_sites.TryGetValue(site.Origin, out var keys))
            {
                if (_sites.Count >= 32) throw new InvalidOperationException("Application signing site limit reached.");
                _sites[site.Origin] = keys = new(StringComparer.Ordinal);
            }
            foreach (var stale in keys.Where(p => p.Value.RetainUntil <= now).Select(p => p.Key).ToArray()) keys.Remove(stale);
            if (!keys.ContainsKey(kid) && keys.Count >= 8) throw new InvalidOperationException("Application signing key rotation limit reached.");
            keys[kid] = new(kid, Base64UrlEncoder.Encode(parameters.Modulus!), Base64UrlEncoder.Encode(parameters.Exponent!), now.AddMinutes(6));
        }
        return kid;
    }
}
