using System.Text.Json.Nodes;
using Wafish.Ingress;
using Wafish.Ingress.Adapter;
using Wafish.Services;
using Yarp.ReverseProxy.Configuration;

var route = new IngressRoute("website", "site.dev.localhost", [new Uri("http://backend-one:5001"), new Uri("http://backend-two")]);
var config = new IngressConfiguration(1, [route]);
var caddy = new CaddyIngressCompiler(internalTls: true);
var traefik = new TraefikIngressCompiler(certificateResolver: "example");
foreach (IIngressCompiler compiler in new IIngressCompiler[] { caddy, traefik })
{
    var result = compiler.Compile(config);
    Require(result.ToJsonString().Contains(route.Host), $"{compiler.Name}: hostname");
    Require(result.ToJsonString().Contains("backend-one"), $"{compiler.Name}: first destination");
    Require(result.ToJsonString().Contains("backend-two"), $"{compiler.Name}: second destination");
    Reject(() => compiler.Compile(config with { Routes = [route, route with { Id = "another" }] }));
    Reject(() => compiler.Compile(config with { Routes = [route with { Destinations = [] }] }));
    Reject(() => compiler.Compile(config with { Routes = [route with { Destinations = [new Uri("https://backend-one")] }] }));
    Reject(() => compiler.Compile(config with { Routes = [route with { Host = "*.dev.localhost" }] }));
    Reject(() => compiler.Compile(config with { Routes = [route with { Destinations = [new Uri("http://backend-one/private")] }] }));
}
var caddyConfig = caddy.Compile(config);
var upstreams = caddyConfig["apps"]!["http"]!["servers"]!["wafish"]!["routes"]![0]!["handle"]![0]!["upstreams"]!;
Require(upstreams[1]!["dial"]!.GetValue<string>() == "backend-two:80", "Caddy: explicit default port");
var traefikConfig = traefik.Compile(config);
Require(traefikConfig["http"]!["routers"]!["wafish-website"]!["tls"]!["certResolver"]!.GetValue<string>() == "example", "Traefik: resolver");
Require(traefikConfig["http"]!["routers"]!["wafish-website"]!["rule"]!.GetValue<string>() == "Host(`site.dev.localhost`)", "Traefik: host rule");
var directory = Directory.CreateTempSubdirectory();
try
{
    var writer = new TraefikConfigurationWriter(directory.FullName);
    await writer.WriteAsync(traefikConfig);
    await writer.WriteAsync(traefik.Compile(config with { Routes = [] }));
    var actual = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(directory.FullName, "wafish-managed.yaml")))!;
    Require(actual["http"]!["routers"]!.AsObject().Count == 0, "Traefik: remove routes");
    Require(directory.GetFiles().Length == 1, "Traefik: temporary files cleaned up");
}
finally
{
    directory.Delete(recursive: true);
}
var snapshot = GatewaySnapshot.Empty with
{
    Version = 12,
    Routes =
    [
        new RouteConfig { RouteId = "one", ClusterId = "backend", Match = new RouteMatch { Hosts = ["site.dev.localhost"], Path = "/one/{**rest}" } },
        new RouteConfig { RouteId = "two", ClusterId = "backend", Match = new RouteMatch { Hosts = ["site.dev.localhost"], Path = "/two/{**rest}" }, AuthorizationPolicy = "protected" },
        new RouteConfig { RouteId = "unapproved", ClusterId = "backend", Match = new RouteMatch { Hosts = ["private.dev.localhost"] } },
        new RouteConfig { RouteId = "wildcard", ClusterId = "backend", Match = new RouteMatch { Hosts = ["*.dev.localhost"] } }
    ],
    Clusters = [new ClusterConfig { ClusterId = "backend", Destinations = new Dictionary<string, DestinationConfig> { ["private"] = new() { Address = "http://private-backend:5000" } } }]
};
var origin = new Uri("http://wafish-proxy:8080");
var projected = GatewayIngressPreview.Project(snapshot, ["SITE.dev.localhost", "unknown.dev.localhost"], origin);
Require(projected.Revision == 12 && projected.Routes.Count == 1, "Projection: active explicitly approved exact hosts only");
Require(projected.Routes[0].Destinations.Single() == origin, "Projection: must route through Wafish, never directly to cluster");
foreach (IIngressCompiler compiler in new IIngressCompiler[] { caddy, traefik })
{
    var native = compiler.Compile(projected).ToJsonString();
    Require(native.Contains("wafish-proxy") && !native.Contains("private-backend"), "Projection: protected route cannot bypass Wafish");
}
Require(GatewayIngressPreview.Project(snapshot with { Routes = [] }, ["site.dev.localhost"], origin).Routes.Count == 0, "Projection: deleted host omitted");
Reject(() => GatewayIngressPreview.Project(snapshot, ["*.dev.localhost"], origin));
Reject(() => GatewayIngressPreview.Project(snapshot, [], new Uri("https://wafish-proxy")));
Console.WriteLine("Ingress compiler regression checks passed.");

static void Require(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void Reject(Action action)
{
    try
    {
        action();
    }
    catch (ArgumentException)
    {
        return;
    }
    throw new InvalidOperationException("Invalid configuration was accepted.");
}
