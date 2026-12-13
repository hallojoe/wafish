using System.Text.Json.Nodes;

namespace Wafish.Ingress;

/// <summary>Compiles the Traefik file provider's dynamic configuration.</summary>
public sealed class TraefikIngressCompiler(string entryPoint = "websecure", string? certificateResolver = null) : IIngressCompiler
{
    public string Name => "Traefik";

    public JsonObject Compile(IngressConfiguration configuration)
    {
        IngressValidation.Validate(configuration);
        var routers = new JsonObject();
        var services = new JsonObject();
        foreach (var route in configuration.Routes)
        {
            var name = $"wafish-{route.Id}";
            var tls = new JsonObject();
            if (!string.IsNullOrWhiteSpace(certificateResolver))
            {
                tls["certResolver"] = certificateResolver;
            }
            routers[name] = new JsonObject
            {
                ["rule"] = $"Host(`{route.Host.ToLowerInvariant()}`)",
                ["entryPoints"] = new JsonArray(JsonValue.Create(entryPoint)),
                ["service"] = name,
                ["tls"] = tls
            };
            var servers = new JsonArray();
            foreach (var destination in route.Destinations)
            {
                servers.Add(new JsonObject { ["url"] = destination.AbsoluteUri });
            }
            services[name] = new JsonObject
            {
                ["loadBalancer"] = new JsonObject { ["servers"] = servers }
            };
        }
        return new JsonObject { ["http"] = new JsonObject { ["routers"] = routers, ["services"] = services } };
    }
}
