using System.Text.Json.Nodes;

namespace Wafish.Ingress;

/// <summary>Compiles a complete configuration for an exclusively Wafish-managed Caddy instance.</summary>
public sealed class CaddyIngressCompiler(string adminListen = "localhost:2019", bool internalTls = false, int httpsPort = 443, bool loopbackOnly = false,
    IngressAcmeProfile? acmeProfile = null) : IIngressCompiler
{
    public string Name => "Caddy";

    public JsonObject Compile(IngressConfiguration configuration)
    {
        IngressValidation.Validate(configuration);
        if (httpsPort is < 1 or > 65535 || loopbackOnly && (httpsPort < 1024 || !internalTls && configuration.FileCertificates is null))
        {
            throw new ArgumentException("Invalid HTTPS listener settings.");
        }
        if (configuration.FileCertificates is not null && internalTls)
        {
            throw new ArgumentException("File certificates cannot be combined with Caddy internal certificate issuance.");
        }
        if (acmeProfile is not null)
        {
            if (internalTls || loopbackOnly || httpsPort != 443)
            {
                throw new ArgumentException("The ACME profile requires a dedicated TLS-ALPN listener on port 443 without internal TLS.");
            }
            acmeProfile.Validate(configuration);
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
        if (configuration.FileCertificates is { } certificates)
        {
            var files = new JsonArray();
            var policies = new JsonArray();
            foreach (var certificate in certificates.OrderBy(item => item.Host, StringComparer.OrdinalIgnoreCase))
            {
                files.Add(new JsonObject
                {
                    ["certificate"] = certificate.CertificatePath,
                    ["key"] = certificate.KeyPath
                });
                policies.Add(new JsonObject
                {
                    ["match"] = new JsonObject { ["sni"] = new JsonArray(JsonValue.Create(certificate.Host.ToLowerInvariant())) },
                    ["protocol_min"] = "tls1.2"
                });
            }
            // Explicit TLS keeps automatic issuance and implicit HTTP redirects disabled.
            // With no approved certificates or routes, do not retain an HTTPS listener.
            if (policies.Count == 0)
            {
                apps["http"]!["servers"] = new JsonObject();
            }
            else
            {
                var server = apps["http"]!["servers"]!["wafish"]!;
                server["automatic_https"] = new JsonObject { ["disable"] = true };
                server["tls_connection_policies"] = policies;
                apps["tls"] = new JsonObject { ["certificates"] = new JsonObject { ["load_files"] = files } };
            }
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
        var result = new JsonObject { ["admin"] = new JsonObject { ["listen"] = adminListen }, ["apps"] = apps };
        if (acmeProfile is not null)
        {
            result["storage"] = new JsonObject { ["module"] = "file_system", ["root"] = acmeProfile.StorageDirectory };
            if (configuration.Routes.Count == 0)
            {
                apps["http"]!["servers"] = new JsonObject();
            }
            else
            {
                var subjects = new JsonArray();
                foreach (var route in configuration.Routes.OrderBy(item => item.Host, StringComparer.OrdinalIgnoreCase))
                {
                    subjects.Add(JsonValue.Create(route.Host.ToLowerInvariant()));
                }
                var issuer = new JsonObject
                {
                    ["module"] = "acme",
                    ["ca"] = acmeProfile.Directory.AbsoluteUri,
                    // Do not fall back to a different ACME endpoint on retries.
                    ["test_ca"] = acmeProfile.Directory.AbsoluteUri,
                    ["email"] = acmeProfile.Email,
                    ["challenges"] = new JsonObject { ["http"] = new JsonObject { ["disabled"] = true } }
                };
                if (acmeProfile.CaRootPath is { } caRoot)
                {
                    issuer["trusted_roots_pem_files"] = new JsonArray(JsonValue.Create(caRoot));
                }
                apps["http"]!["servers"]!["wafish"]!["automatic_https"] = new JsonObject { ["disable_redirects"] = true };
                apps["tls"] = new JsonObject
                {
                    ["automation"] = new JsonObject
                    {
                        ["policies"] = new JsonArray(new JsonObject
                        {
                            ["subjects"] = subjects,
                            ["issuers"] = new JsonArray(issuer)
                        })
                    }
                };
            }
        }
        return result;
    }
}
