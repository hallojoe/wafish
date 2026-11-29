using Wafish.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Wafish.Storage.Sqlite;

/// <summary>
/// Extension methods for registering SQLite storage services.
/// </summary>
public static class StorageServiceCollectionExtensions
{
    /// <summary>
    /// Register SQLite storage repositories based on <c>Gateway:Storage</c> configuration section.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    public static IServiceCollection AddWafishStorage(this IServiceCollection services)
    {
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, TimeProvider.System);
        services.AddOptions<StorageOptions>()
            .BindConfiguration(StorageOptions.SectionName);

        // Shared connection factory. Schema migration is triggered lazily on first
        // connection use (via Lazy<Task> in SqliteConnectionFactory), eliminating the
        // startup race condition that existed when migrator was a parallel IHostedService.
        services.AddSingleton<SqliteConnectionFactory>();
        services.AddSingleton<IStorageCapabilitiesProvider>(sp => sp.GetRequiredService<SqliteConnectionFactory>());
        services.AddSingleton<IStorageBackupProvider>(sp => sp.GetRequiredService<SqliteConnectionFactory>());
        services.AddSingleton<IDbConnectionFactory>(sp => sp.GetRequiredService<SqliteConnectionFactory>());

        services.AddSingleton<IConfigurationSnapshotRepository, SqliteConfigurationSnapshotRepository>();

        // Individual repositories
        services.AddSingleton<IRouteRepository, SqliteRouteRepository>();
        services.AddSingleton<IClusterRepository, SqliteClusterRepository>();
        services.AddSingleton<IConfigHistoryRepository, SqliteConfigHistoryRepository>();
        services.AddSingleton<IAuditLogRepository, SqliteAuditLogRepository>();
        services.AddSingleton<IProxyLogRepository, SqliteProxyLogRepository>();
        services.AddSingleton<IPluginConfigurationRepository, SqlitePluginConfigurationRepository>();
        services.AddSingleton<IGatewayPluginRepository, SqliteGatewayPluginRepository>();
        services.AddSingleton<IPluginRuntimeStateRepository, SqlitePluginRuntimeStateRepository>();
        services.AddSingleton<ILogSettingsRepository, SqliteLogSettingsRepository>();
        services.AddSingleton<IOperatorViewRepository, SqliteOperatorViewRepository>();
        services.AddSingleton<IMediaSourceRepository, SqliteMediaSourceRepository>();
        services.AddSingleton<IControllerRepository, SqliteControllerRepository>();
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<IVisitorProviderRepository, SqliteVisitorProviderRepository>(services);
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<IVisitorAccountRepository, SqliteVisitorAccountRepository>(services);
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<IVisitorAccountLinkRepository, SqliteVisitorAccountLinkRepository>(services);
        services.AddSingleton<IWebhookSettingsRepository, SqliteWebhookSettingsRepository>();
        services.AddSingleton<IWebhookDeliveryRecordRepository, SqliteWebhookDeliveryRecordRepository>();

        // AI repositories (always registered; tables created by migration)
        services.AddSingleton<IAIConversationRepository, SqliteAIConversationRepository>();
        services.AddSingleton<IAIAnalysisRepository, SqliteAIAnalysisRepository>();

        return services;
    }
}
