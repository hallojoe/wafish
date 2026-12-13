using System.Text.Json.Nodes;
using Wafish.Ingress;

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
