using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;

namespace Wafish.Runtime.InternalExecution;

/// <summary>
/// Conservative freshness bounds for the opt-in aggregate application cache.
/// </summary>
internal static class InternalResponseCachePolicy
{
    /// <summary>
    /// Handles lifetime internal response cache policy.
    /// </summary>
    /// <param name="headers">The HTTP headers used for this operation.</param>
    /// <param name="now">The now used for internal response cache policy.</param>
    internal static TimeSpan? Lifetime(IHeaderDictionary headers, DateTimeOffset now)
    {
        if (headers.SetCookie.Count > 0 || headers.Vary.Count > 0 || headers.Pragma.Count > 0)
        {
            return null;
        }

        var lifetime = TimeSpan.FromMinutes(5);
        if (headers.CacheControl.Count > 0)
        {
            if (!CacheControlHeaderValue.TryParse(headers.CacheControl.ToString(), out var control) ||
                control.NoStore || control.NoCache || control.Private || control.Extensions.Count > 0)
            {
                return null;
            }

            if ((control.SharedMaxAge ?? control.MaxAge) is { } maxAge)
            {
                lifetime = maxAge < lifetime ? maxAge : lifetime;
            }
        }
        if (headers.Expires.Count > 0)
        {
            if (!DateTimeOffset.TryParseExact(headers.Expires.ToString(), "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expires))
            {
                return null;
            }

            var remaining = expires - now;
            if (remaining < lifetime)
            {
                lifetime = remaining;
            }
        }

        var age = TimeSpan.Zero;
        if (headers.Age.Count > 0)
        {
            if (!long.TryParse(headers.Age.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds > 300)
            {
                return null;
            }

            age = TimeSpan.FromSeconds(seconds);
        }
        if (headers.Date.Count > 0)
        {
            if (!DateTimeOffset.TryParseExact(headers.Date.ToString(), "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
            {
                return null;
            }

            var apparentAge = now - date;
            if (apparentAge > age)
            {
                age = apparentAge;
            }
        }
        // Over-subtracting age from an Expires bound is conservative and avoids serving stale data.
        lifetime -= age;
        return lifetime > TimeSpan.Zero ? lifetime : null;
    }

    /// <summary>
    /// Handles identity internal response cache policy.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    internal static string? Identity(HttpContext context)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);

        bool Add(string? value)
        {
            value ??= "";
            if (value.Length > 32768 || buffer.Length + Encoding.UTF8.GetByteCount(value) + 5 > 65536)
            {
                return false;
            }

            writer.Write(value);
            return true;
        }
        var identities = context.User.Identities.Take(17).ToArray();
        if (identities.Length > 16)
        {
            return null;
        }

        writer.Write(identities.Length);

        foreach (var identity in identities)
        {
            if (identity.Actor != null || identity.BootstrapContext != null && identity.BootstrapContext is not string ||
                !Add(identity.AuthenticationType) || !Add(identity.IsAuthenticated.ToString()) || !Add(identity.NameClaimType) ||
                !Add(identity.RoleClaimType) || !Add(identity.Label) || !Add(identity.BootstrapContext as string))
            {
                return null;
            }

            var claims = identity.Claims.Take(513).ToArray();
            if (claims.Length > 512)
            {
                return null;
            }

            writer.Write(claims.Length);

            foreach (var claim in claims)
            {
                if (!Add(claim.Type) || !Add(claim.Value) || !Add(claim.ValueType) || !Add(claim.Issuer) || !Add(claim.OriginalIssuer) || claim.Properties.Count > 64)
                {
                    return null;
                }

                writer.Write(claim.Properties.Count);

                foreach (var property in claim.Properties.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    if (!Add(property.Key) || !Add(property.Value))
                    {
                        return null;
                    }
                }
            }
        }

        if (context.Request.Headers.Count > 128)
        {
            return null;
        }

        writer.Write(context.Request.Headers.Count);

        foreach (var header in context.Request.Headers.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!Add(header.Key.ToLowerInvariant()) || header.Value.Count > 128)
            {
                return null;
            }

            writer.Write(header.Value.Count);

            foreach (var value in header.Value)
            {
                if (!Add(value))
                {
                    return null;
                }
            }
        }

        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
    }
}
