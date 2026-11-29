using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Wafish.Storage;

/// <summary>
/// Optional storage contracts available to a host.
/// </summary>
[Flags, JsonConverter(typeof(JsonStringEnumConverter))]
public enum StorageFeature { None = 0, Encryption = 1, ConsistentBackup = 2, AtomicConfiguration = 4, AtomicBindings = 8, ConfigurationReceipts = 16, AtomicChangeSets = 32 }

/// <summary>
/// Provider support without connection strings or secret values.
/// </summary>
/// <param name="Provider">The provider included in this storage capabilities.</param>
/// <param name="Features">The features included in this storage capabilities.</param>
/// <param name="EncryptionEnabled">The encryption enabled included in this storage capabilities.</param>
public sealed record StorageCapabilities(string Provider, StorageFeature Features, bool EncryptionEnabled);

/// <summary>
/// Defines how callers obtain storage capabilities data.
/// </summary>
public interface IStorageCapabilitiesProvider
{
    /// <summary>
    /// Returns capabilities for the current operation.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    ValueTask<StorageCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Declares the storage capabilities a gateway host must register.
/// </summary>
public sealed class StorageRequirements
{
    public StorageFeature Required { get; set; }
    public bool RequireEncryptionEnabled { get; set; }
}

/// <summary>
/// Provides extension methods to configure storage requirements in the host.
/// </summary>
public static class StorageRequirementsExtensions
{
    /// <summary>
    /// Rejects unsupported requirements during host startup, before requests are accepted.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    /// <param name="configure">The configure used for storage requirements.</param>
    public static IServiceCollection AddWafishStorageRequirements(this IServiceCollection services, Action<StorageRequirements> configure)
    {
        services.Configure(configure);
        services.AddHostedService<StorageRequirementsValidator>();
        return services;
    }
}

/// <summary>
/// Checks storage requirements rules before callers use the result.
/// </summary>
/// <param name="services">The service provider used to resolve dependencies.</param>
/// <param name="options">The options that supply settings for storage requirements validator.</param>
internal sealed class StorageRequirementsValidator(IServiceProvider services, IOptions<StorageRequirements> options) : IHostedService
{
    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var requirement = options.Value;
        if (requirement.Required == StorageFeature.None && !requirement.RequireEncryptionEnabled)
        {
            return;
        }

        var provider = services.GetService<IStorageCapabilitiesProvider>()
                       ?? throw new InvalidOperationException("The storage provider does not report capabilities.");
        var capabilities = await provider.GetCapabilitiesAsync(cancellationToken);
        if ((capabilities.Features & requirement.Required) != requirement.Required || requirement.RequireEncryptionEnabled && !capabilities.EncryptionEnabled)
        {
            throw new InvalidOperationException("The storage provider does not satisfy the configured requirements.");
        }
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Defines how callers obtain storage backup data.
/// </summary>
public interface IStorageBackupProvider
{
    /// <summary>
    /// Creates a consistent backup. The caller owns and must dispose the returned backup.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<StorageBackup> CreateBackupAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// An owned backup stream. Disposal releases the stream and provider temporary resources.
/// </summary>
/// <param name="content">The content included in this storage backup.</param>
/// <param name="fileName">The file name included in this storage backup.</param>
/// <param name="encrypted">The encrypted included in this storage backup.</param>
/// <param name="cleanup">The cleanup included in this storage backup.</param>
public sealed class StorageBackup(Stream content, string fileName, bool encrypted, Func<ValueTask> cleanup) : IAsyncDisposable
{
    private int _disposed;
    public Stream Content { get; } = content;
    public string FileName { get; } = fileName;
    public bool Encrypted { get; } = encrypted;

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await Content.DisposeAsync();
        }
        finally
        {
            await cleanup();
        }
    }
}
