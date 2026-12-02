using System.Net;
using System.Text.Encodings.Web;
using Wafish.ReactUi;
using Yarp.ReverseProxy.Configuration;

var builder = WebApplication.CreateBuilder(args);
var targets = builder.Configuration.GetSection("Console:Targets").GetChildren()
    .Select(section => ConsoleTarget.Read(section, builder.Environment.IsDevelopment())).ToArray();
if (targets.Length == 0 || targets.DistinctBy(t => t.Origin.IdnHost, StringComparer.OrdinalIgnoreCase).Count() != targets.Length)
{
    throw new InvalidOperationException("Configure a distinct browser hostname for each console target.");
}

var routes = new List<RouteConfig>();
var clusters = new List<ClusterConfig>();
foreach (var target in targets)
{
    var transforms = new List<IReadOnlyDictionary<string, string>>
    {
        new Dictionary<string, string> { ["PathRemovePrefix"] = "/wafish" },
        new Dictionary<string, string> { ["PathPrefix"] = target.Address.AbsolutePath.TrimEnd('/') },
        new Dictionary<string, string> { ["RequestHeaderOriginalHost"] = "true" }
    };
    if (target.Origin.Scheme == "http")
    {
        // Both sides of the development proxy require a direct loopback connection.
        transforms.Add(new Dictionary<string, string> { ["X-Forwarded"] = "Off" });
    }
    routes.Add(new RouteConfig
    {
        RouteId = target.Id,
        ClusterId = target.Id,
        Match = new RouteMatch { Hosts = [target.Origin.Authority], Path = "/wafish/{**rest}" },
        Transforms = transforms
    });
    clusters.Add(new ClusterConfig
    {
        ClusterId = target.Id,
        Destinations = new Dictionary<string, DestinationConfig>
        {
            ["admin"] = new() { Address = target.Address.GetLeftPart(UriPartial.Authority) }
        }
    });
}
builder.Services.AddReverseProxy().LoadFromMemory(routes, clusters);
var app = builder.Build();
app.Use(async (context, next) =>
{
    var authority = context.Request.Scheme + "://" + context.Request.Host;
    var target = targets.FirstOrDefault(t => t.Origin.GetLeftPart(UriPartial.Authority).Equals(authority, StringComparison.OrdinalIgnoreCase));
    if (target == null || (target.Origin.Scheme == "http" &&
        (context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address))))
    {
        context.Response.StatusCode = 403;
        return;
    }

    var origin = context.Request.Headers.Origin;
    if ((origin.Count != 0 && (origin.Count != 1 || !string.Equals(origin[0], authority, StringComparison.OrdinalIgnoreCase))) ||
        (context.Request.Path.StartsWithSegments("/wafish") && context.Request.Headers["Sec-Fetch-Site"] == "cross-site"))
    {
        context.Response.StatusCode = 403;
        return;
    }

    foreach (var header in context.Request.Headers.Keys.Where(name =>
        name.Equals("Forwarded", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("X-Original-", StringComparison.OrdinalIgnoreCase)).ToArray())
    {
        context.Request.Headers.Remove(header);
    }

    context.Response.OnStarting(() =>
    {
        if (context.Response.Headers.ContainsKey("Set-Cookie"))
        {
            var headers = context.Response.GetTypedHeaders();
            var cookies = headers.SetCookie;
            foreach (var cookie in cookies)
            {
                // A target session belongs only to its configured console hostname.
                cookie.Domain = default;
            }
            headers.SetCookie = cookies;
        }
        return Task.CompletedTask;
    });
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    await next();
});
app.MapGet("/", () =>
{
    var encoder = HtmlEncoder.Default;
    var links = targets.Select(t => $"<li><a href=\"{encoder.Encode(new Uri(t.Origin, "/console").AbsoluteUri)}\">{encoder.Encode(t.Id)}</a></li>");
    return Results.Content("<!doctype html><html lang=en><title>Wafish targets</title><main><h1>Select a Wafish target</h1><ul>" +
        string.Join("", links) + "</ul></main></html>", "text/html; charset=utf-8");
});
app.MapStandaloneWafishConsole();
app.MapReverseProxy();
app.Run();

/// <summary>
/// Identifies one deployment-configured target and its browser origin.
/// </summary>
/// <param name="Id">The operator-visible target identifier.</param>
/// <param name="Origin">The dedicated browser origin.</param>
/// <param name="Address">The upstream administration URL, including its prefix.</param>
internal sealed record ConsoleTarget(string Id, Uri Origin, Uri Address)
{
    /// <summary>
    /// Validates trusted target addresses before starting any listener.
    /// </summary>
    /// <param name="section">The deployment configuration for one target.</param>
    /// <param name="development">Whether the host permits loopback HTTP.</param>
    internal static ConsoleTarget Read(IConfigurationSection section, bool development)
    {
        var origin = new Uri(section["Origin"] ?? throw new InvalidOperationException("Set the target Origin."));
        var address = new Uri(section["Address"] ?? throw new InvalidOperationException("Set the target Address."));
        foreach (var uri in new[] { origin, address })
        {
            if (!uri.IsAbsoluteUri || !(uri.Scheme == "https" || development && uri.Scheme == "http" && uri.IsLoopback) ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            {
                throw new InvalidOperationException("Console target URLs require HTTPS or development loopback HTTP.");
            }
        }
        if (origin.AbsolutePath != "/" || origin.Scheme != address.Scheme || address.AbsolutePath.Trim('/').Length == 0 ||
            !address.AbsolutePath.Trim('/').Split('/').All(segment => segment.Length > 0 && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
        {
            throw new InvalidOperationException("Specify a browser origin and an administration URL with its prefix.");
        }
        return new(section.Key, origin, address);
    }
}
