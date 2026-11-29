using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wafish.Plugin.Media;
using Wafish.Storage;

namespace Wafish.Runtime.Management;

/// <summary>
/// Restores local sources before hosted services compile persisted route bindings.
/// </summary>
internal sealed class LocalMediaSourceRestore(IServiceProvider services) : IHostedLifecycleService
{
    /// <inheritdoc/>
    public async Task StartingAsync(CancellationToken token)
    {
        if (services.GetService<ManagedGatewayOptions>() == null && services.GetService<MediaCatalog>() is { AllowManagedSources: true } catalog)
        {
            var repository = services.GetRequiredService<IMediaSourceRepository>();
            var state = MediaSourceState.From(await repository.ReadAsync("local", token));
            catalog.Activate(catalog.Prepare(state.Active));
        }
    }

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken token) => Task.CompletedTask;
    /// <inheritdoc/>
    public Task StartedAsync(CancellationToken token) => Task.CompletedTask;
    /// <inheritdoc/>
    public Task StoppingAsync(CancellationToken token) => Task.CompletedTask;
    /// <inheritdoc/>
    public Task StopAsync(CancellationToken token) => Task.CompletedTask;
    /// <inheritdoc/>
    public Task StoppedAsync(CancellationToken token) => Task.CompletedTask;
}
