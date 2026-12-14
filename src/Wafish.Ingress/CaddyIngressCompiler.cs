using System.Text.Json.Nodes;

namespace Wafish.Ingress;

/// <summary>Compiles a complete configuration for an exclusively Wafish-managed Caddy instance.</summary>
public sealed class CaddyIngressCompiler(string adminListen = "localhost:2019", bool internalTls = false, int httpsPort = 443, bool loopbackOnly = false) : IIngressCompiler
{
    public string Name => "Caddy";

    public JsonObject Compile(IngressConfiguration configuration)
    {
        IngressValidation.Validate(configuration);
        if (httpsPort is < 1 or > 65535 || loopbackOnly && (!internalTls || httpsPort < 1024))
        {
            throw new ArgumentException("Invalid HTTPS listener settings.");
        }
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
            var proxy = new JsonObject
            {
                ["handler"] = "reverse_proxy",
                ["upstreams"] = upstreams,
                ["load_balancing"] = new JsonObject
                {
                    ["selection_policy"] = new JsonObject { ["policy"] = "round_robin" }
                }
            };
            if (route.HealthCheck is { } health)
            {
                proxy["health_checks"] = new JsonObject
                {
                    ["active"] = new JsonObject
                    {
                        ["uri"] = health.Path,
                        ["interval"] = health.IntervalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "s",
                        ["timeout"] = health.TimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "s",
                        ["expect_status"] = health.ExpectedStatus
                    }
                };
            }
            routes.Add(new JsonObject
            {
                ["@id"] = $"wafish-{route.Id}",
                ["match"] = new JsonArray(new JsonObject { ["host"] = new JsonArray(JsonValue.Create(route.Host.ToLowerInvariant())) }),
                ["handle"] = new JsonArray(proxy),
                ["terminal"] = true
            });
        }
        var apps = new JsonObject
        {
            ["http"] = new JsonObject
            {
                ["servers"] = new JsonObject
                {
                    ["wafish"] = new JsonObject { ["listen"] = new JsonArray(JsonValue.Create($"{(loopbackOnly ? "127.0.0.1" : "")}:{httpsPort}")), ["routes"] = routes }
                }
            }
        };
        if (httpsPort != 443)
        {
            apps["http"]!["https_port"] = httpsPort;
        }
        if (loopbackOnly)
        {
            apps["http"]!["servers"]!["wafish"]!["automatic_https"] = new JsonObject { ["disable_redirects"] = true };
            apps["pki"] = new JsonObject
            {
                ["certificate_authorities"] = new JsonObject
                {
                    ["local"] = new JsonObject { ["install_trust"] = false }
                }
            };
        }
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
