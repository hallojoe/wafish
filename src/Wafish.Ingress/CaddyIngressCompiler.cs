using System.Text.Json.Nodes;

namespace Wafish.Ingress;

/// <summary>Compiles a complete configuration for an exclusively Wafish-managed Caddy instance.</summary>
public sealed class CaddyIngressCompiler(string adminListen = "localhost:2019", bool internalTls = false) : IIngressCompiler
{
    public string Name => "Caddy";

    public JsonObject Compile(IngressConfiguration configuration)
    {
        IngressValidation.Validate(configuration);
        var routes = new JsonArray();
        foreach (var route in configuration.Routes)
        {
            var upstreams = new JsonArray();
            foreach (var destination in route.Destinations)
            {
                // Caddy dial addresses require an explicit port, including the default HTTP port.
                var host = destination.IdnHost.Trim('[', ']');
                if (destination.HostNameType == UriHostNameType.IPv6)
                {
                    host = $"[{host}]";
                }
                upstreams.Add(new JsonObject { ["dial"] = $"{host}:{destination.Port}" });
            }
            routes.Add(new JsonObject
            {
                ["@id"] = $"wafish-{route.Id}",
                ["match"] = new JsonArray(new JsonObject { ["host"] = new JsonArray(JsonValue.Create(route.Host.ToLowerInvariant())) }),
                ["handle"] = new JsonArray(new JsonObject
                {
                    ["handler"] = "reverse_proxy",
                    ["upstreams"] = upstreams,
                    ["load_balancing"] = new JsonObject
                    {
                        ["selection_policy"] = new JsonObject { ["policy"] = "round_robin" }
                    }
                }),
                ["terminal"] = true
            });
        }
        var apps = new JsonObject
        {
            ["http"] = new JsonObject
            {
                ["servers"] = new JsonObject
                {
                    ["wafish"] = new JsonObject { ["listen"] = new JsonArray(JsonValue.Create(":443")), ["routes"] = routes }
                }
            }
        };
        if (internalTls && configuration.Routes.Count > 0)
        {
            var subjects = new JsonArray();
            foreach (var route in configuration.Routes)
            {
                subjects.Add(JsonValue.Create(route.Host.ToLowerInvariant()));
            }
            apps["tls"] = new JsonObject
            {
                ["automation"] = new JsonObject
                {
                    ["policies"] = new JsonArray(new JsonObject
                    {
                        ["subjects"] = subjects,
                        ["issuers"] = new JsonArray(new JsonObject { ["module"] = "internal" })
                    })
                }
            };
        }
        return new JsonObject { ["admin"] = new JsonObject { ["listen"] = adminListen }, ["apps"] = apps };
    }
}
