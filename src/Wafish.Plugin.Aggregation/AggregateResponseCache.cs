using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Wafish.Services;

namespace Wafish.Plugin.Aggregation;

/// <summary>
/// Bounded host-local storage. Entries contain only successful, identity-partitioned buffered reads.
/// </summary>
/// <param name="clock">The clock used to measure time and schedule delays.</param>
public sealed class AggregateResponseCache(TimeProvider clock)
{
    public const int MaxEntries = 128;
    public const long MaxBytes = 32L * 1024 * 1024;

    /// <summary>
    /// Keeps the payload and expiry of one cached aggregate response.
    /// </summary>
    /// <param name="Calls">The calls included in this entry.</param>
    /// <param name="Responses">The responses included in this entry.</param>
    /// <param name="Body">The body included in this entry.</param>
    /// <param name="Expires">The expires included in this entry.</param>
    /// <param name="Size">The size included in this entry.</param>
    /// <param name="Sequence">The sequence included in this entry.</param>
    internal sealed record Entry(InternalRouteCall[] Calls, InternalRouteResponse[] Responses, byte[] Body, DateTimeOffset Expires, long Size, long Sequence);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private long _bytes;
    private long _sequence;
    internal DateTimeOffset Now => clock.GetUtcNow();

    /// <summary>
    /// Returns aggregate response cache for the current operation.
    /// </summary>
    /// <param name="key">The key used for aggregate response cache.</param>
    internal Entry? Get(string key)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry))
            {
                return null;
            }

            if (entry.Expires > Now)
            {
                return entry;
            }

            Remove(key);
            return null;
        }
    }

    /// <summary>
    /// Handles store aggregate response cache.
    /// </summary>
    /// <param name="key">The key used for aggregate response cache.</param>
    /// <param name="calls">The calls used for aggregate response cache.</param>
    /// <param name="responses">The responses used for aggregate response cache.</param>
    /// <param name="body">The body used for aggregate response cache.</param>
    /// <param name="expires">The expires used for aggregate response cache.</param>
    internal void Store(string key, InternalRouteCall[] calls, InternalRouteResponse[] responses, byte[] body, DateTimeOffset expires)
    {
        var size = body.LongLength + responses.Sum(response => response.Body.LongLength) +
            calls.Sum(call => 2L * (call.Path.Length + call.QueryString.Length + call.RouteUid.Length + (call.ForwardHeaders?.Sum(header => header.Length) ?? 0)) + 1024) + 128;
        if (size > MaxBytes || expires <= Now)
        {
            return;
        }

        lock (_gate)
        {
            foreach (var expired in _entries.Where(pair => pair.Value.Expires <= Now).Select(pair => pair.Key).ToArray())
            {
                Remove(expired);
            }

            Remove(key);

            while (_entries.Count >= MaxEntries || _bytes + size > MaxBytes)
                Remove(_entries.MinBy(pair => (pair.Value.Expires, pair.Value.Sequence)).Key);

            _entries.Add(key, new(calls, responses, body, expires, size, ++_sequence));
            _bytes += size;
        }
    }

    /// <summary>
    /// Handles evict aggregate response cache.
    /// </summary>
    /// <param name="key">The key used for aggregate response cache.</param>
    internal void Evict(string key)
    {
        lock (_gate)
            Remove(key);
    }

    /// <summary>
    /// Removes aggregate response cache from the current data.
    /// </summary>
    /// <param name="key">The key used for aggregate response cache.</param>
    private void Remove(string key)
    {
        if (_entries.Remove(key, out var previous))
        {
            _bytes -= previous.Size;
        }
    }

    /// <summary>
    /// Handles key aggregate response cache.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="config">The config used for aggregate response cache.</param>
    /// <param name="revision">The revision used for aggregate response cache.</param>
    internal static string? Key(HttpContext context, CompiledAggregation config, long revision)
    {
        // Explicit cache bypass also avoids retaining data from no-store requests.
        if (context.Request.Headers.CacheControl.Count > 0 || context.Request.Headers.Pragma.Count > 0 ||
            context.Request.Headers.Range.Count > 0 || context.Request.Headers.IfNoneMatch.Count > 0 || context.Request.Headers.IfModifiedSince.Count > 0 ||
            context.Request.Headers.IfMatch.Count > 0 || context.Request.Headers.IfUnmodifiedSince.Count > 0 || context.Request.Headers.IfRange.Count > 0)
        {
            return null;
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var size = 0;

        bool Add(string? value)
        {
            value ??= "";
            if (value.Length > 32768)
            {
                return false;
            }

            var bytes = Encoding.UTF8.GetBytes(value);
            size += bytes.Length + 4;
            if (size > 65536)
            {
                return false;
            }

            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            hash.AppendData(length);
            hash.AppendData(bytes);
            return true;
        }
        foreach (var value in new[] { revision.ToString(CultureInfo.InvariantCulture), JsonSerializer.Serialize(config),
            context.Request.Method, context.Request.Scheme, context.Request.Host.Value, context.Request.PathBase.Value,
            context.Request.Path.Value, context.Request.QueryString.Value, context.Connection.RemoteIpAddress?.ToString() })
        {
            if (!Add(value))
            {
                return null;
            }
        }

        if (context.Request.RouteValues.Count > 64 || !Add(context.Request.RouteValues.Count.ToString(CultureInfo.InvariantCulture)))
        {
            return null;
        }

        foreach (var pair in context.Request.RouteValues.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!Add(pair.Key) || !Add(Convert.ToString(pair.Value, CultureInfo.InvariantCulture)))
            {
                return null;
            }
        }

        var identities = context.User.Identities.Take(17).ToArray();
        if (identities.Length > 16 || !Add(identities.Length.ToString(CultureInfo.InvariantCulture)))
        {
            return null;
        }

        foreach (var identity in identities)
        {
            if (identity.Actor != null || identity.BootstrapContext != null && identity.BootstrapContext is not string)
            {
                return null;
            }

            if (!Add(identity.AuthenticationType) || !Add(identity.IsAuthenticated.ToString()) || !Add(identity.NameClaimType) ||
                !Add(identity.RoleClaimType) || !Add(identity.Label) || !Add(identity.BootstrapContext as string))
            {
                return null;
            }

            var claims = identity.Claims.Take(513).ToArray();
            if (claims.Length > 512 || !Add(claims.Length.ToString(CultureInfo.InvariantCulture)))
            {
                return null;
            }

            foreach (var claim in claims)
            {
                if (!Add(claim.Type) || !Add(claim.Value) || !Add(claim.ValueType) || !Add(claim.Issuer) || !Add(claim.OriginalIssuer))
                {
                    return null;
                }

                if (claim.Properties.Count > 64 || !Add(claim.Properties.Count.ToString(CultureInfo.InvariantCulture)))
                {
                    return null;
                }

                foreach (var property in claim.Properties.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    if (!Add(property.Key) || !Add(property.Value))
                    {
                        return null;
                    }
                }
            }
        }

        if (!Add("headers"))
        {
            return null;
        }

        foreach (var name in config.Children.SelectMany(child => child.ForwardHeaders).Concat(["Authorization", "Cookie"])
                     .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (!Add(name.ToLowerInvariant()))
            {
                return null;
            }

            var values = context.Request.Headers[name];
            if (!Add(values.Count.ToString(CultureInfo.InvariantCulture)))
            {
                return null;
            }

            foreach (var value in values)
            {
                if (!Add(value))
                {
                    return null;
                }
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
