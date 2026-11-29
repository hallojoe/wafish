using Microsoft.Extensions.DependencyInjection;
using Wafish.Plugins;
using Wafish.Services;
using Wafish.Storage.Entities;

namespace Wafish.Dashboard.Infrastructure.Plugin;

/// <summary>
/// Prepares plugin lifecycle changes to accompany a gateway configuration update.
/// </summary>
/// <param name="services">The service provider used to resolve dependencies.</param>
internal sealed class ConfigurationChangeSetRuntime(IServiceProvider services) : IConfigurationChangeSetRuntime
{
    /// <inheritdoc/>
    public void Validate(IReadOnlyList<PluginBindingEntity> bindings)
    {
        // Resolve after core construction; installed plugins can themselves depend on core configuration services.
        var plugins = services.GetRequiredService<IGatewayPluginManager>();
        var schemas = services.GetRequiredService<IPluginConfigurationSchemaValidator>();

        foreach (var binding in bindings)
        {
            var manifest = plugins.GetManifest(binding.PluginId) ?? throw new ArgumentException("Binding plugin is not installed.");
            if (binding.Enabled && !plugins.IsPluginEnabled(binding.PluginId))
            {
                throw new ArgumentException("Binding plugin is disabled.");
            }

            var scope = binding.Scope == PluginBindingScope.Route ? PluginScope.Route : PluginScope.Cluster;
            if (!manifest.Scopes.Contains(scope))
            {
                throw new ArgumentException("Binding scope is not supported by this plugin.");
            }

            var schema = manifest.Schemas.SingleOrDefault(s => s.Version == binding.SchemaVersion)
                         ?? throw new ArgumentException("Binding schema version is not supported.");
            if (!schemas.TryValidate(binding.ConfigJson, schema.ConfigJsonSchema, out var normalized, out var error))
            {
                throw new ArgumentException("Binding configuration is invalid: " + error);
            }

            binding.ConfigJson = normalized;
            binding.PluginVersion = manifest.Version;
        }
    }

    /// <inheritdoc/>
    public async Task<IConfigurationChangeSetPreparation> PrepareAsync(IReadOnlyList<PluginBindingEntity> bindings, CancellationToken cancellationToken)
    {
        var plugins = services.GetRequiredService<IGatewayPluginManager>();
        var domains = services.GetRequiredService<IPluginRuntimeDomainManager>();
        var ids = plugins.GetAllManifests().Where(m => plugins.IsPluginEnabled(m.Id)).Select(m => m.Id).ToArray();
        var preparation = await domains.PrepareAsync(ids, cancellationToken);

        try
        {
            var health = await preparation.CheckHealthAsync(cancellationToken);
            if (health.Status == PluginHealthStatus.Unhealthy)
            {
                throw new InvalidOperationException("Candidate runtime is unhealthy.");
            }

            return new Preparation(preparation);
        }
        catch
        {
            await preparation.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Coordinates preparation operations for the gateway runtime.
    /// </summary>
    /// <param name="inner">The inner included in this preparation.</param>
    private sealed class Preparation(PluginRuntimeDomainPreparation inner) : IConfigurationChangeSetPreparation
    {
        /// <inheritdoc/>
        public Task CommitAsync(CancellationToken cancellationToken) => inner.CommitAsync(cancellationToken);

        /// <inheritdoc/>
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
