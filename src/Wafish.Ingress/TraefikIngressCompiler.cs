using System.Text.Json.Nodes;

namespace Wafish.Ingress;

/// <summary>Compiles the Traefik file provider's dynamic configuration.</summary>
public sealed class TraefikIngressCompiler(string entryPoint = "websecure", string? certificateResolver = null) : IIngressCompiler
{
    public string Name => "Traefik";

    public JsonObject Compile(IngressConfiguration configuration)
    {
        IngressValidation.Validate(configuration);
        if (configuration.FileCertificates is not null && !string.IsNullOrWhiteSpace(certificateResolver))
        {
            throw new ArgumentException("File certificates cannot be combined with a Traefik certificate resolver.");
        }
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
            // Equal-weight round robin is the default in the pinned Traefik 3.5 runtime.
            var balancer = new JsonObject { ["servers"] = servers };
            if (route.HealthCheck is { } health)
            {
                balancer["healthCheck"] = new JsonObject
                {
                    ["path"] = health.Path,
                    ["interval"] = health.IntervalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "s",
                    ["timeout"] = health.TimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "s",
                    ["status"] = health.ExpectedStatus,
                    ["followRedirects"] = false
                };
            }
            services[name] = new JsonObject { ["loadBalancer"] = balancer };
        }
        var result = new JsonObject { ["http"] = new JsonObject { ["routers"] = routers, ["services"] = services } };
        if (configuration.FileCertificates is { } certificates)
        {
            var files = new JsonArray();
            foreach (var certificate in certificates.OrderBy(item => item.Host, StringComparer.OrdinalIgnoreCase))
            {
                files.Add(new JsonObject
                {
                    ["certFile"] = certificate.CertificatePath,
                    ["keyFile"] = certificate.KeyPath
                });
            }
            result["tls"] = new JsonObject
            {
                ["certificates"] = files,
                ["options"] = new JsonObject
                {
                    ["default"] = new JsonObject { ["sniStrict"] = true, ["minVersion"] = "VersionTLS12" }
                }
            };
        }
        return result;
    }
}
