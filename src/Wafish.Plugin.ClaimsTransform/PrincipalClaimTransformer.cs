using System.Collections.Immutable;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Wafish.Plugins;
using Yarp.ReverseProxy.Model;

namespace Wafish.Plugin.ClaimsTransform;

/// <summary>
/// Lists the supported values for principal claim action.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<PrincipalClaimAction>))]
public enum PrincipalClaimAction { Add, Replace, Remove }

/// <summary>
/// A rule targets authenticated identities with the exact authentication type.
/// </summary>
/// <param name="Action">The action included in this principal claim rule.</param>
/// <param name="AuthenticationType">The authentication type included in this principal claim rule.</param>
/// <param name="Claim">The claim included in this principal claim rule.</param>
/// <param name="Value">The optional value for this operation.</param>
/// <param name="SourceClaim">The optional source claim for this operation.</param>
/// <param name="Issuer">The optional issuer for this operation.</param>
/// <param name="SourceIssuer">The optional source issuer for this operation.</param>
/// <param name="Required">The required included in this principal claim rule.</param>
public sealed record PrincipalClaimRule(PrincipalClaimAction Action, string AuthenticationType, string Claim,
    string? Value = null, string? SourceClaim = null, string? Issuer = null, string? SourceIssuer = null, bool Required = true);

/// <summary>
/// Applies a route's claim rules before authorization evaluates the request.
/// </summary>
public sealed class PrincipalClaimTransformer : IGatewayPrincipalTransformer
{
    public const string Issuer = "urn:wafish:claims-transform";

    /// <summary>
    /// Groups the values that describe request state.
    /// </summary>
    /// <param name="Route">The route included in this request state.</param>
    /// <param name="Original">The principal whose identity and claims are used by this operation.</param>
    /// <param name="Result">The principal whose identity and claims are used by this operation.</param>
    /// <param name="Error">The error included in this request state.</param>
    private sealed record RequestState(object Route, ClaimsPrincipal Original, ClaimsPrincipal Result, int? Error);

    /// <summary>
    /// Checks the conditions for requires transformation.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    public static bool RequiresTransformation(HttpContext context)
    {
        var route = context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?.Config;
        return route?.Metadata?.ContainsKey(ClaimsTransformCompiler.MetadataKey) == true &&
            ClaimsTransformProvider.GetConfiguration(route).PrincipalRules.Length > 0;
    }

    /// <summary>
    /// Checks the conditions for was transformed.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    internal static bool WasTransformed(HttpContext context) => context.Features.Get<RequestState>() is { Error: null } state &&
        ReferenceEquals(state.Result, context.User) && ReferenceEquals(state.Route, context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?.Config);

    /// <summary>
    /// Checks the supplied rule before it is used by principal claim transformer.
    /// </summary>
    /// <param name="rule">The rule to check before use.</param>
    internal static void Validate(PrincipalClaimRule rule)
    {
        static bool Text(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);
        if (rule == null || !Enum.IsDefined(rule.Action) || !Text(rule.AuthenticationType, 256) || !Text(rule.Claim, 256) ||
            rule.Issuer != null && !Text(rule.Issuer, 256) || rule.SourceIssuer != null && !Text(rule.SourceIssuer, 256))
        {
            throw new ArgumentException("Invalid principal claim selector.");
        }

        if (rule.Action == PrincipalClaimAction.Remove)
        {
            if (rule.Value != null || rule.SourceClaim != null || rule.SourceIssuer != null)
            {
                throw new ArgumentException("Remove rules cannot supply values.");
            }
        }
        else if ((rule.Value == null) == (rule.SourceClaim == null) || rule.Value != null && !Text(rule.Value, 4096) ||
                 rule.SourceClaim != null && !Text(rule.SourceClaim, 256) || rule.SourceIssuer != null && rule.SourceClaim == null)
        {
            throw new ArgumentException("Principal rules require exactly one literal value or source claim.");
        }
    }

    /// <summary>
    /// Gets an isolated authenticated principal before route-specific transformations.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    public static ClaimsPrincipal CloneAuthenticatedPrincipal(HttpContext context)
    {
        var state = context.Features.Get<RequestState>();
        return Clone(state?.Original ?? context.User);
    }

    /// <inheritdoc/>
    public int? Transform(HttpContext context)
    {
        var route = context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?.Config;
        if (route?.Metadata?.ContainsKey(ClaimsTransformCompiler.MetadataKey) != true)
        {
            return null;
        }

        var config = ClaimsTransformProvider.GetConfiguration(route);
        if (config.PrincipalRules.Length == 0)
        {
            return null;
        }

        var state = context.Features.Get<RequestState>();
        if (state != null && ReferenceEquals(state.Route, route) &&
            (ReferenceEquals(context.User, state.Original) || ReferenceEquals(context.User, state.Result)))
        {
            context.User = state.Result;
            return state.Error;
        }

        var original = context.User;
        var transformed = Evaluate(config.PrincipalRules, original);
        context.Features.Set(new RequestState(route, original, transformed.Principal, transformed.ErrorStatus));
        // Failed transformations never expose partially modified claims to subsequent policies.
        if (transformed.ErrorStatus == null)
        {
            context.User = transformed.Principal;
        }

        return transformed.ErrorStatus;
    }

    /// <summary>
    /// Handles evaluate principal claim transformer.
    /// </summary>
    /// <param name="rules">The rules used for principal claim transformer.</param>
    /// <param name="principal">The principal whose identity and claims are used by this operation.</param>
    public static (ClaimsPrincipal Principal, int? ErrorStatus) Evaluate(ImmutableArray<PrincipalClaimRule> rules, ClaimsPrincipal principal)
    {
        var clone = Clone(principal);
        if (!clone.Identities.Any(i => i.IsAuthenticated))
        {
            return (clone, 401);
        }

        var addedBytes = 0;

        foreach (var rule in rules)
        {
            var identities = clone.Identities.Where(i => i.IsAuthenticated && i.AuthenticationType == rule.AuthenticationType).Take(2).ToArray();
            if (identities.Length != 1)
            {
                if (rule.Required || identities.Length > 1)
                {
                    return (Clone(principal), 403);
                }
                else
                {
                    continue;
                }
            }
            var identity = identities[0];
            var targets = identity.FindAll(rule.Claim).Where(c => rule.Issuer == null || c.Issuer == rule.Issuer).ToArray();
            if (rule.Action == PrincipalClaimAction.Remove)
            {
                if (targets.Length == 0 && rule.Required)
                {
                    return (Clone(principal), 403);
                }

                foreach (var target in targets)
                {
                    identity.RemoveClaim(target);
                }

                continue;
            }

            Claim? source = null;
            if (rule.SourceClaim != null)
            {
                var sources = identity.FindAll(rule.SourceClaim).Where(c => rule.SourceIssuer == null || c.Issuer == rule.SourceIssuer)
                    .DistinctBy(c => (c.Value, c.Issuer, c.OriginalIssuer, c.ValueType)).Take(2).ToArray();
                if (sources.Length != 1)
                {
                    if (rule.Required || sources.Length > 1)
                    {
                        return (Clone(principal), 403);
                    }
                    else
                    {
                        continue;
                    }
                }
                source = sources[0];
            }

            var value = source?.Value ?? rule.Value!;
            var bytes = System.Text.Encoding.UTF8.GetByteCount(value);
            addedBytes += bytes;
            if (bytes > 4096 || addedBytes > 16384 || value.Any(char.IsControl))
            {
                return (Clone(principal), 403);
            }

            if (rule.Action == PrincipalClaimAction.Replace)
            {
                foreach (var target in targets)
                {
                    identity.RemoveClaim(target);
                }
            }

            if (identity.Claims.Any(c => c.Type == rule.Claim && c.Value == value && c.Issuer == Issuer))
            {
                continue;
            }

            var claim = new Claim(rule.Claim, value, source?.ValueType ?? ClaimValueTypes.String, Issuer, source?.OriginalIssuer ?? Issuer);
            if (source != null)
            {
                claim.Properties["wafish:source-issuer"] = source.Issuer;
            }

            identity.AddClaim(claim);
        }

        return (clone, null);
    }

    /// <summary>
    /// Copies principal claim transformer so changes can be made independently.
    /// </summary>
    /// <param name="principal">The principal whose identity and claims are used by this operation.</param>
    private static ClaimsPrincipal Clone(ClaimsPrincipal principal) => new(principal.Identities.Select(identity => new ClaimsIdentity(identity)));
}
