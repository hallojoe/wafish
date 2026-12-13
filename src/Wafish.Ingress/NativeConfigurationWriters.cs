using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wafish.Ingress;

/// <summary>Replaces all configuration on a dedicated Caddy instance.</summary>
public sealed class CaddyConfigurationWriter(HttpClient client)
{
    public async Task ApplyAsync(JsonObject configuration, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync("/load", configuration, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

/// <summary>Publishes one owned Traefik file. File delivery is not activation verification.</summary>
public sealed class TraefikConfigurationWriter(string directory)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task WriteAsync(JsonObject configuration, CancellationToken cancellationToken = default)
    {
        var target = Path.Combine(directory, "wafish-managed.yaml");
        var temporary = Path.Combine(directory, $".wafish-{Guid.NewGuid():N}.tmp");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            // JSON flow syntax is valid YAML; the file provider requires a YAML or TOML extension.
            await File.WriteAllTextAsync(temporary, configuration.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
