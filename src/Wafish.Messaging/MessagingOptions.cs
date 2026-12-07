using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Storage;

namespace Wafish.Messaging;

/// <summary>
/// Composes the optional website messaging services.
/// </summary>
public static class MessagingRegistration
{
    /// <summary>
    /// Registers the App beside the host's Wafish SQLite storage.
    /// </summary>
    /// <param name="services">The host service collection.</param>
    public static IServiceCollection AddWafishMessaging(this IServiceCollection services)
    {
        services.AddOptions<MessagingOptions>().BindConfiguration("Gateway:Messaging")
            .Validate(options => options.IsValid(), "Invalid messaging website or client configuration.").ValidateOnStart();
        services.AddSingleton<MessagingStore>();
        services.AddSingleton<MessagingAdministration>();
        services.AddHostedService<MessagingMaintenance>();
        services.AddSingleton<EmailTemplates>();
        services.AddSingleton<TransactionalEmail>();
        services.AddSingleton<Subscriptions>();
        services.AddSingleton<Campaigns>();
        services.AddSingleton<MessagingDeliveryStore>();
        return services;
    }
}

/// <summary>
/// Defines enabled website origins and their trusted clients.
/// </summary>
public sealed class MessagingOptions
{
    public Dictionary<string, MessagingWebsite> Websites { get; set; } = new(StringComparer.Ordinal);

    public MessagingRetention Retention { get; set; } = new();

    /// <summary>
    /// Checks website origins, credentials, rate limits, and retention intervals.
    /// </summary>
    internal bool IsValid() => Retention.DeliveryContentDays is >= 1 and <= 3650 && Retention.ConsentHistoryDays is >= 1 and <= 36500 &&
        Websites.All(item => MessagingRules.Key(item.Key) && VisitorIdentityRules.Origin(item.Value.Origin) &&
            item.Value.TransactionalPerSecond is >= 1 and <= 1000 && item.Value.BulkPerSecond is >= 1 and <= 1000 &&
            item.Value.Clients.All(client => MessagingRules.Key(client.Key) && client.Value.Templates.All(MessagingRules.Key) &&
                !string.IsNullOrWhiteSpace(client.Value.SecretReference))) &&
        Websites.Values.DistinctBy(site => site.Origin, StringComparer.OrdinalIgnoreCase).Count() == Websites.Count;
}

/// <summary>
/// Binds a messaging website to its canonical HTTPS origin.
/// </summary>
public sealed class MessagingWebsite
{
    public string Origin { get; set; } = "";
    public int TransactionalPerSecond { get; set; } = 25;
    public int BulkPerSecond { get; set; } = 25;
    public Dictionary<string, MessagingClient> Clients { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> CredentialReferences { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Restricts backend submission credentials to specific templates.
/// </summary>
public sealed class MessagingClient
{
    public string SecretReference { get; set; } = "";
    public bool CanImportContacts { get; set; }
    public string[] Templates { get; set; } = [];
}

/// <summary>
/// Identifies the consent policy and execution group for a delivery.
/// </summary>
public enum MessagePurpose { Transactional, Subscription }

/// <summary>
/// Common input limits for stored messaging identifiers.
/// </summary>
internal static class MessagingRules
{
    /// <summary>
    /// Accepts bounded ASCII identifiers for website messaging configuration.
    /// </summary>
    /// <param name="value">The value to validate or digest.</param>
    internal static bool Key(string? value) => value is { Length: > 0 and <= 100 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
}
