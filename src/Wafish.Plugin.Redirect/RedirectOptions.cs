using System.Text.Json.Serialization;

namespace Wafish.Plugin.Redirect;

/// <summary>
/// Lists the supported values for redirect mode.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RedirectMode>))]
public enum RedirectMode { Target, HttpsOnly }

/// <summary>
/// Lists the supported values for redirect query mode.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RedirectQueryMode>))]
public enum RedirectQueryMode { Discard, Preserve }

/// <summary>
/// Holds the settings that control redirect.
/// </summary>
public sealed record RedirectOptions
{
    public RedirectMode Mode { get; init; } = RedirectMode.Target;
    public string? Target { get; init; }
    public int StatusCode { get; init; } = 307;
    public RedirectQueryMode QueryMode { get; init; } = RedirectQueryMode.Discard;
    public string[] AllowedHosts { get; init; } = [];
    public int HttpsPort { get; init; } = 443;
}

/// <summary>
/// One redirect evaluation. Invalid results never contain a location.
/// </summary>
/// <param name="Outcome">The outcome included in this redirect result.</param>
/// <param name="StatusCode">The HTTP status code for the response.</param>
/// <param name="Location">The optional location for this operation.</param>
/// <param name="Error">The optional error for this operation.</param>
public sealed record RedirectResult(string Outcome, int? StatusCode = null, string? Location = null, string? Error = null);
