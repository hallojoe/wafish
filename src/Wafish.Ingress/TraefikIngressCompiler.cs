using System.Text.Json.Nodes;

namespace Wafish.Ingress;

/// <summary>Compiles the Traefik file provider's dynamic configuration.</summary>
public sealed class TraefikIngressCompiler(string entryPoint = "websecure", string? certificateResolver = null,
    IngressAcmeProfile? acmeProfile = null) : IIngressCompiler
{
    public string Name => "Traefik";

    /// <summary>
    /// Compiles the trusted host's startup fragment. Merge it with the dedicated file provider and private administration configuration.
    /// </summary>
    public JsonObject CompileAcmeStartupConfiguration()
    {
        var profile = acmeProfile ?? throw new InvalidOperationException("No host-owned ACME profile was selected.");
        ValidateAcmeSettings();
        var acme = new JsonObject
        {
            ["caServer"] = profile.Directory.AbsoluteUri,
            ["email"] = profile.Email,
            ["storage"] = profile.StorageDirectory + "/acme.json",
            ["tlsChallenge"] = new JsonObject(),
            ["keyType"] = "EC256"
        };
        if (profile.CaRootPath is { } caRoot)
        {
            acme["caCertificates"] = new JsonArray(JsonValue.Create(caRoot));
            acme["caSystemCertPool"] = false;
        }
        return new JsonObject
        {
            ["entryPoints"] = new JsonObject { [entryPoint] = new JsonObject { ["address"] = ":443" } },
            ["certificatesResolvers"] = new JsonObject { [profile.ResolverName] = new JsonObject { ["acme"] = acme } }
        };
    }

    /// <summary>
    /// Rejects ambiguous resolver and entry point selection.
    /// </summary>
    private void ValidateAcmeSettings()
    {
        if (!string.IsNullOrEmpty(certificateResolver) || string.IsNullOrEmpty(entryPoint) ||
            !entryPoint.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            throw new ArgumentException("The host-owned ACME profile requires an unambiguous HTTPS entry point and prohibits another resolver.");
        }
    }

    public JsonObject Compile(IngressConfiguration configuration)
    {
        IngressValidation.Validate(configuration);
        if (configuration.FileCertificates is not null && !string.IsNullOrWhiteSpace(certificateResolver))
        {
            throw new ArgumentException("File certificates cannot be combined with a Traefik certificate resolver.");
        }
        if (acmeProfile is not null)
        {
            ValidateAcmeSettings();
            acmeProfile.Validate(configuration);
        }
        var routers = new JsonObject();
        var services = new JsonObject();
        foreach (var route in configuration.Routes)
        {
            var name = $"wafish-{route.Id}";
            var tls = new JsonObject();
            if (acmeProfile is not null)
            {
                tls["certResolver"] = acmeProfile.ResolverName;
            }
            else if (!string.IsNullOrWhiteSpace(certificateResolver))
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
