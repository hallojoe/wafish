using System.Diagnostics;

namespace SampleLocalService;

/// <summary>
/// Carries the sample backend identity for registration, responses, and traces.
/// </summary>
/// <param name="Value">The value included in this sample instance identity.</param>
public sealed record SampleInstanceIdentity(string Value)
{
    /// <summary>
    /// Resolves sample instance identity using the available inputs.
    /// </summary>
    /// <param name="configuration">The configuration source to read for this operation.</param>
    public static SampleInstanceIdentity Resolve(IConfiguration configuration)
    {
        var configured = configuration["Gateway:Registration:InstanceId"];
        return new(string.IsNullOrWhiteSpace(configured) ? "standalone-" + Guid.NewGuid().ToString("N") : configured);
    }

    /// <summary>
    /// Applies sample instance identity to the current operation.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    public void Apply(HttpContext context)
    {
        context.Response.Headers["X-Backend-Instance"] = Value;
        Activity.Current?.SetTag("gateway.destination.instance", Value);
    }
}
