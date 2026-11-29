using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wafish.Performance;

/// <summary>
/// Groups the values that describe benchmark manifest.
/// </summary>
/// <param name="SchemaVersion">The schema version included in this benchmark manifest.</param>
/// <param name="ConfigurationHash">The configuration hash included in this benchmark manifest.</param>
/// <param name="Configuration">The configuration included in this benchmark manifest.</param>
internal sealed record BenchmarkManifest(int SchemaVersion, string ConfigurationHash, JsonNode? Configuration)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// Creates benchmark manifest from the supplied inputs.
    /// </summary>
    /// <param name="configuration">The configuration used for benchmark manifest.</param>
    public static BenchmarkManifest Create(object configuration)
    {
        var normalized = Normalize(JsonSerializer.SerializeToNode(configuration, Json));
        var text = normalized?.ToJsonString() ?? "null";
        return new(1, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant(), normalized);
    }

    /// <summary>
    /// Converts benchmark manifest to the expected form.
    /// </summary>
    /// <param name="node">The node used for benchmark manifest.</param>
    private static JsonNode? Normalize(JsonNode? node)
    {
        if (node is JsonObject map)
        {
            var result = new JsonObject();

            foreach (var item in map.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                result[item.Key] = Sensitive(item.Key) ? JsonValue.Create("[redacted]") : Normalize(item.Value);
            }

            return result;
        }
        if (node is JsonArray array)
        {
            return new JsonArray(array.Select(Normalize).ToArray());
        }

        return node?.DeepClone();
    }

    /// <summary>
    /// Checks the conditions for sensitive benchmark manifest.
    /// </summary>
    /// <param name="key">The key used for benchmark manifest.</param>
    private static bool Sensitive(string key) => key.Contains("password", StringComparison.OrdinalIgnoreCase) || key.Contains("secret", StringComparison.OrdinalIgnoreCase)
        || key.Contains("connectionString", StringComparison.OrdinalIgnoreCase) || key.Equals("apiKey", StringComparison.OrdinalIgnoreCase)
        || key.Equals("authorization", StringComparison.OrdinalIgnoreCase) || key.Equals("token", StringComparison.OrdinalIgnoreCase);
}
