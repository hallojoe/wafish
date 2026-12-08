using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Infrastructure.Auth;

namespace Wafish.Messaging.Administration;

/// <summary>
/// Maps the App workspace through the host's Wafish administration authorization policy.
/// </summary>
public static class MessagingAdminEndpoints
{
    /// <summary>
    /// Maps protected operations for the configured websites at the administration prefix.
    /// </summary>
    /// <param name="endpoints">The administration host route builder.</param>
    public static void MapWafishMessagingAdministration(this IEndpointRouteBuilder endpoints)
    {
        var services = endpoints.ServiceProvider;
        var store = services.GetRequiredService<MessagingStore>();
        if (store.Websites.Count == 0)
        {
            return;
        }

        var prefix = services.GetRequiredService<IOptions<DashboardOptions>>().Value.RoutePrefix.Trim('/');
        var group = endpoints.MapGroup("/" + prefix + "/api/messaging");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var auth = http.RequestServices.GetRequiredService<IDashboardAuthorizationService>();
            if (!await auth.IsAuthorizedAsync(http))
            {
                return Results.StatusCode(http.Response.StatusCode == 429 ? 429 : 401);
            }
            var permission = http.GetEndpoint()?.Metadata.GetMetadata<DashboardPermissionAttribute>()?.Permission ?? DashboardPermission.Read;
            var permissions = http.RequestServices.GetRequiredService<IDashboardPermissionService>();
            if (!await permissions.IsAllowedAsync(http, permission, "Messaging" + http.Request.Path, http.RequestAborted) ||
                http.Request.Headers.Origin.Count > 0 && http.Request.Headers.Origin.ToString() != http.Request.Scheme + "://" + http.Request.Host)
            {
                return Results.StatusCode(403);
            }
            if (http.Request.RouteValues["website"] is string website && (!store.Websites.ContainsKey(website) || !Allowed(http, website)))
            {
                return Results.NotFound();
            }
            try
            {
                return await next(context);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (MessagingConflictException)
            {
                return Results.Conflict();
            }
            catch (ArgumentException)
            {
                return Results.BadRequest();
            }
        });
        group.MapGet("/websites", (HttpContext http) => store.Websites.Keys.Where(key => Allowed(http, key)).Order().ToArray())
            .WithName("Wafish.Messaging.Websites");
        var site = group.MapGroup("/{website}");
        site.MapGet("/records/{collection}", (string website, string collection, int? offset, MessagingAdministration admin, CancellationToken ct) =>
            admin.ReadAsync(website, collection, offset ?? 0, ct));
        site.MapGet("/overview", async (string website, MessagingAdministration admin, IConfiguration config, CancellationToken ct) =>
        {
            var (sender, uncertain, recent) = await admin.OverviewAsync(website, ct);
            var url = config[$"Gateway:Messaging:Websites:{website}:MailpitInbox"];
            var mailpit = Uri.TryCreate(url, UriKind.Absolute, out var inbox) && inbox.IsLoopback &&
                inbox.Scheme is "http" or "https" && inbox.UserInfo.Length == 0 ? inbox.AbsoluteUri : null;
            return new { sender, uncertain, recent, mailpit };
        });
        site.MapGet("/templates/{name}/{locale}/{version:long}", async (string website, string name, string locale, long version,
            EmailTemplates templates, CancellationToken ct) =>
        {
            var (content, variables) = await templates.ReadVersionAsync(website, name, locale, version, ct);
            return new { content, variables };
        });
        site.MapGet("/deliveries/{id:guid}", async (string website, Guid id, MessagingAdministration admin, CancellationToken ct) =>
            await admin.ReceiptAsync(website, id, ct) is { } receipt ? Results.Ok(receipt) : Results.NotFound());
        site.MapPut("/providers/{purpose}", async (string website, MessagePurpose purpose, EmailProvider value, EmailTemplates templates, CancellationToken ct) =>
        {
            await templates.SetProviderAsync(website, purpose, value, ct);
            return Results.NoContent();
        }).WithMetadata(new DashboardPermissionAttribute(DashboardPermission.CredentialManagement));
        var write = new DashboardPermissionAttribute(DashboardPermission.ConfigurationWrite);
        site.MapPost("/templates", (string website, TemplateInput value, EmailTemplates templates, CancellationToken ct) =>
            templates.PublishAsync(website, value.Name, value.Locale, value.Content, ct)).WithMetadata(write);
        site.MapPost("/preview", (string website, PreviewInput value, EmailTemplates templates, CancellationToken ct) =>
            templates.PreviewAsync(website, value.Name, value.Locale, value.Variables, value.Version, ct));
        site.MapPost("/test", (string website, TestInput value, HttpContext http, MessagingAdministration admin, CancellationToken ct) =>
            admin.TestAsync(website, value.Name, value.Locale, value.Variables, value.Recipient, DashboardPermissionService.Actor(http), value.Version, ct)).WithMetadata(write);
        site.MapPost("/lists", async (string website, SubscriptionList value, Subscriptions subscriptions, CancellationToken ct) =>
        {
            await subscriptions.SaveListAsync(website, value, ct);
            return Results.NoContent();
        }).WithMetadata(write);
        site.MapPost("/contacts", async (string website, ContactInput value, Subscriptions subscriptions, CancellationToken ct) =>
        {
            await subscriptions.ImportAsync(website, value.Email, value.Lists, value.Evidence, ct);
            return Results.NoContent();
        }).WithMetadata(write);
        site.MapPost("/campaigns", (string website, CampaignRequest value, Campaigns campaigns, CancellationToken ct) =>
            campaigns.ScheduleAsync(website, value, ct)).WithMetadata(write);
        site.MapGet("/campaigns/{id:guid}", async (string website, Guid id, Campaigns campaigns, CancellationToken ct) =>
            await campaigns.ProgressAsync(website, id, ct) is { } result ? Results.Ok(result) : Results.NotFound());
        site.MapPost("/campaigns/{id:guid}/cancel", async (string website, Guid id, Campaigns campaigns, CancellationToken ct) =>
        {
            await campaigns.CancelAsync(website, id, ct);
            return Results.NoContent();
        }).WithMetadata(write);
        site.MapPost("/suppression", async (string website, ReportInput value, HttpContext http, MessagingAdministration admin, CancellationToken ct) =>
        {
            await admin.SuppressAsync(website, value.Email, value.Reason, value.Evidence, DashboardPermissionService.Actor(http), ct);
            return Results.NoContent();
        }).WithMetadata(write);
        if (services.GetService<IServiceProviderIsService>()?.IsService(typeof(IMessagingReconciliation)) == true)
        {
            site.MapGet("/deliveries/{id:guid}/attempt", (string website, Guid id, IMessagingReconciliation review, CancellationToken ct) =>
                review.AttemptAsync(website, id, ct));
            site.MapPost("/deliveries/{id:guid}/resolve", async (string website, Guid id, Decision value, HttpContext http,
                IMessagingReconciliation review, CancellationToken ct) =>
            {
                await review.ResolveAsync(website, id, value.Attempt, value.Accepted, value.Evidence, DashboardPermissionService.Actor(http), ct);
                return Results.NoContent();
            }).WithMetadata(write);
        }
    }

    /// <summary>
    /// Checks the operator’s website claims for this workspace.
    /// </summary>
    /// <param name="http">The current HTTP request context.</param>
    /// <param name="website">The configured website key.</param>
    private static bool Allowed(HttpContext http, string website)
    {
        var sites = http.User.FindAll("wafish.messaging.site").ToArray();
        return sites.Length == 0 || sites.Any(claim => claim.Value == website);
    }

    /// <summary>
    /// Carries a new localized template version.
    /// </summary>
    /// <param name="Name">The website template or list identifier.</param>
    /// <param name="Locale">The template language tag.</param>
    /// <param name="Content">The email subject and bodies.</param>
    private sealed record TemplateInput(string Name, string Locale, EmailContent Content);
    /// <summary>
    /// Carries the substitutions for a template preview.
    /// </summary>
    /// <param name="Name">The website template or list identifier.</param>
    /// <param name="Locale">The template language tag.</param>
    /// <param name="Variables">The named template substitutions.</param>
    /// <param name="Version">The selected published version, or null for the latest.</param>
    private sealed record PreviewInput(string Name, string Locale, Dictionary<string, string> Variables, long? Version = null);
    /// <summary>
    /// Identifies the template and mailbox for an operator test.
    /// </summary>
    /// <param name="Name">The website template or list identifier.</param>
    /// <param name="Locale">The template language tag.</param>
    /// <param name="Variables">The named template substitutions.</param>
    /// <param name="Recipient">The destination mailbox.</param>
    /// <param name="Version">The selected published version, or null for the latest.</param>
    private sealed record TestInput(string Name, string Locale, Dictionary<string, string> Variables, string Recipient, long? Version = null);
    /// <summary>
    /// Carries the import memberships and permission evidence.
    /// </summary>
    /// <param name="Email">The destination mailbox.</param>
    /// <param name="Lists">The selected website list identifiers.</param>
    /// <param name="Evidence">The recorded evidence for this change.</param>
    private sealed record ContactInput(string Email, string[] Lists, string Evidence);
    /// <summary>
    /// Carries a verified suppression report.
    /// </summary>
    /// <param name="Email">The destination mailbox.</param>
    /// <param name="Reason">The verified suppression category.</param>
    /// <param name="Evidence">The recorded evidence for this change.</param>
    private sealed record ReportInput(string Email, string Reason, string Evidence);
    /// <summary>
    /// Identifies the journal attempt and the operator’s verified result.
    /// </summary>
    /// <param name="Attempt">The recipient journal attempt identifier.</param>
    /// <param name="Accepted">Whether the provider confirmed acceptance.</param>
    /// <param name="Evidence">The recorded evidence for this change.</param>
    private sealed record Decision(string Attempt, bool Accepted, string Evidence);
}
