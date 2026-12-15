using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Wafish.Ingress;

/// <summary>Uses the private Caddy API for an exclusively managed instance.</summary>
public sealed class CaddyDeploymentTarget(HttpClient client) : IIngressDeploymentTarget
{
    public string Name => "Caddy";

    public Task DeliverAsync(JsonObject configuration, CancellationToken cancellationToken) =>
        new CaddyConfigurationWriter(client).ApplyAsync(configuration, cancellationToken);

    public async Task<bool> IsObservedAsync(JsonObject configuration, CancellationToken cancellationToken)
    {
        var current = await client.GetFromJsonAsync<JsonNode>("config/", cancellationToken);
        return JsonNode.DeepEquals(configuration, current);
    }
}

/// <summary>Writes the owned file and observes the private Traefik runtime API.</summary>
/// <remarks>Use a dedicated instance with a single writer. This checks managed HTTP objects, not certificate or backend health.</remarks>
public sealed class TraefikDeploymentTarget(TraefikConfigurationWriter writer, HttpClient statusClient) : IIngressDeploymentTarget
{
    public string Name => "Traefik";

    public Task DeliverAsync(JsonObject configuration, CancellationToken cancellationToken) =>
        writer.WriteAsync(configuration, cancellationToken);

    public async Task<bool> IsObservedAsync(JsonObject configuration, CancellationToken cancellationToken)
    {
        var current = await statusClient.GetFromJsonAsync<JsonObject>("api/rawdata", cancellationToken);
        return current is not null && Matches(configuration, current);
    }

    /// <summary>Checks expected managed router and service names, enabled status and core configuration.</summary>
    public static bool Matches(JsonObject expected, JsonObject actual)
    {
        if (expected["http"] is not JsonObject http ||
            http["routers"] is not JsonObject routers || http["services"] is not JsonObject services)
        {
            return false;
        }
        return MatchesObjects(routers, actual["routers"], true) && MatchesObjects(services, actual["services"], false);
    }

    private static bool MatchesObjects(JsonObject expected, JsonNode? actual, bool routers)
    {
        // Require an explicit runtime collection; an unexpected API shape is not proof of deletion.
        if (actual is not JsonObject observed)
        {
            return false;
        }
        var owned = observed.Where(item => item.Key.StartsWith("wafish-", StringComparison.OrdinalIgnoreCase) &&
            item.Key.EndsWith("@file", StringComparison.Ordinal)).ToArray();
        if (owned.Length != expected.Count)
        {
            return false;
        }
        foreach (var item in expected)
        {
            if (item.Value is not JsonObject desired || observed[item.Key + "@file"] is not JsonObject current ||
                current["status"]?.ToString() != "enabled" ||
                (current["error"] is JsonArray errors && errors.Count != 0))
            {
                return false;
            }
            if (routers)
            {
                var service = current["service"]?.ToString();
                if (!JsonNode.DeepEquals(desired["rule"], current["rule"]) ||
                    !JsonNode.DeepEquals(desired["entryPoints"], current["entryPoints"]) ||
                    (service != desired["service"]?.ToString() && service != desired["service"]?.ToString() + "@file") ||
                    current["tls"] is not JsonObject currentTls || desired["tls"] is not JsonObject desiredTls ||
                    !JsonNode.DeepEquals(desiredTls["certResolver"], currentTls["certResolver"]) ||
                    current["middlewares"] is JsonArray { Count: > 0 })
                {
                    return false;
                }
            }
            else
            {
                if (desired["loadBalancer"] is not JsonObject desiredBalancer ||
                    current["loadBalancer"] is not JsonObject currentBalancer ||
                    desiredBalancer["servers"] is not JsonArray desiredServers ||
                    currentBalancer["servers"] is not JsonArray currentServers ||
                    !MatchesHealthCheck(desiredBalancer["healthCheck"], currentBalancer["healthCheck"]) ||
                    !desiredServers.Select(server => server?["url"]?.ToString())
                        .SequenceEqual(currentServers.Select(server => server?["url"]?.ToString()), StringComparer.Ordinal))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static bool MatchesHealthCheck(JsonNode? desired, JsonNode? observed)
    {
        if (desired is null)
        {
            return observed is null;
        }

        return desired is JsonObject expected && observed is JsonObject actual &&
            JsonNode.DeepEquals(expected["path"], actual["path"]) &&
            JsonNode.DeepEquals(expected["status"], actual["status"]) &&
            JsonNode.DeepEquals(expected["followRedirects"], actual["followRedirects"]) &&
            MatchesDuration(expected["interval"], actual["interval"]) &&
            MatchesDuration(expected["timeout"], actual["timeout"]) &&
            actual["method"]?.ToString() is null or "" or "GET" &&
            actual["mode"]?.ToString() is null or "" or "http" &&
            actual["scheme"]?.ToString() is null or "" or "http" &&
            actual["hostname"]?.ToString() is null or "" &&
            (actual["port"] is null || actual["port"]?.ToString() == "0") &&
            (actual["headers"] is null || actual["headers"] is JsonObject { Count: 0 });
    }

    private static bool MatchesDuration(JsonNode? desired, JsonNode? observed)
    {
        if (JsonNode.DeepEquals(desired, observed))
        {
            return true;
        }

        var text = desired?.ToString();
        return text is not null && text.EndsWith('s') &&
            long.TryParse(text[..^1], out var seconds) &&
            observed is JsonValue value && value.TryGetValue<long>(out var nanoseconds) &&
            nanoseconds == seconds * 1_000_000_000L;
    }
}
