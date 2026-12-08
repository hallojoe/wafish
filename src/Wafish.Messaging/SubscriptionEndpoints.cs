using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Plugins;

namespace Wafish.Messaging;

/// <summary>
/// Maps public website signup and mailbox-authorized preference operations.
/// </summary>
internal static class SubscriptionEndpoints
{
    /// <summary>
    /// Maps subscription routes and their website authorization rules.
    /// </summary>
    /// <param name="endpoints">The host endpoint builder.</param>
    /// <param name="store">The website messaging store.</param>
    internal static void Map(IEndpointRouteBuilder endpoints, MessagingStore store)
    {
        var group = endpoints.MapGroup("/_wafish/messaging");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["Referrer-Policy"] = "strict-origin";
            var origin = http.Request.Scheme + "://" + http.Request.Host;
            var site = store.Websites.FirstOrDefault(e => e.Value.Origin.Equals(origin, StringComparison.OrdinalIgnoreCase));
            if (site.Value == null)
            {
                return Results.NotFound();
            }
            if (http.Request.Headers.Origin.Count != 0 && !string.Equals(http.Request.Headers.Origin.ToString(), origin, StringComparison.OrdinalIgnoreCase))
            {
                return Results.StatusCode(403);
            }
            http.Items[typeof(MessagingWebsite)] = site.Key;
            try
            {
                return await next(context);
            }
            catch (UnauthorizedAccessException)
            {
                return Results.StatusCode(403);
            }
            catch (ArgumentException)
            {
                return Results.BadRequest();
            }
        });

        group.MapGet("/lists", (HttpContext http, Subscriptions service, CancellationToken ct) => service.ListsAsync(Site(http), true, ct));
        group.MapPost("/subscribe", async (HttpContext http, SubscriptionRequest request, Subscriptions service, CancellationToken ct) =>
        {
            await service.RequestAsync(Site(http), request, http.Connection.RemoteIpAddress?.ToString() ?? "unknown", ct);
            return Results.Accepted();
        });
        group.MapGet("/confirm", (string token) => Form("Confirm subscription", token));
        group.MapPost("/confirm", async (HttpContext http, Subscriptions service, CancellationToken ct) =>
        {
            var token = await TokenAsync(http, ct);
            var preference = await service.ConfirmAsync(Site(http), token, ct);
            if (http.Request.HasFormContentType)
            {
                var link = preference == null ? "" : $"<p><a href=\"preferences?token={preference}\">Manage preferences</a></p>";
                return Page("Subscription confirmed", link);
            }
            return Results.Ok(new { confirmed = true, preferenceToken = preference });
        });
        group.MapGet("/preferences", async (HttpContext http, string token, Subscriptions service, CancellationToken ct) =>
        {
            var current = await service.PreferencesAsync(Site(http), token, ct);
            if (!http.Request.GetTypedHeaders().Accept.Any(accept => accept.MediaType.Value == "text/html"))
            {
                return Results.Ok(current);
            }
            var lists = await service.ListsAsync(Site(http), true, ct);
            var fields = string.Concat(lists.Select(list => $"<p><label><input type='checkbox' name='lists' value='{WebUtility.HtmlEncode(list.Name)}' " +
                $"{(current.Lists.Contains(list.Name) ? "checked" : "")}>{WebUtility.HtmlEncode(list.Title)}</label></p>"));
            return Page("Email preferences", $"<form method='post'>{fields}<label><input type='checkbox' name='optout' " +
                $"{(current.MarketingOptOut ? "checked" : "")}>Stop all marketing email</label><p><button>Save preferences</button></p></form>");
        });
        group.MapPost("/preferences", async (HttpContext http, Subscriptions service, CancellationToken ct) =>
        {
            if (http.Request.HasFormContentType)
            {
                var form = await http.Request.ReadFormAsync(ct);
                await service.UpdatePreferencesAsync(Site(http), http.Request.Query["token"].ToString(),
                    new(form["lists"].Select(name => name!).ToArray(), form.ContainsKey("optout")), ct);
                return Page("Preferences saved", "");
            }
            var change = await http.Request.ReadFromJsonAsync<PreferenceChange>(ct) ?? throw new ArgumentException();
            await service.UpdatePreferencesAsync(Site(http), change.Token, new(change.Lists, change.MarketingOptOut), ct);
            return Results.NoContent();
        });
        group.MapPost("/preferences/link", async (HttpContext http, TokenBody proof, Subscriptions service, CancellationToken ct) =>
        {
            var visitor = http.RequestServices.GetService<IWebsiteVisitorAccount>();
            var account = visitor == null ? null : await visitor.AuthorizeChangeAsync(http);
            if (account == null)
            {
                return Results.StatusCode(403);
            }
            await service.LinkAccountAsync(Site(http), proof.Token, account, ct);
            return Results.NoContent();
        });
        group.MapGet("/unsubscribe", (string token) => Form("Unsubscribe", token));
        group.MapPost("/unsubscribe", async (HttpContext http, Subscriptions service, CancellationToken ct) =>
        {
            await service.UnsubscribeAsync(Site(http), await TokenAsync(http, ct), ct);
            return Results.NoContent();
        });
    }

    /// <summary>
    /// Resolves the enabled website for the current operation.
    /// </summary>
    /// <param name="http">The current HTTP request context.</param>
    private static string Site(HttpContext http) => (string)http.Items[typeof(MessagingWebsite)]!;

    /// <summary>
    /// Builds the response page for a mailbox action.
    /// </summary>
    /// <param name="title">The display title.</param>
    /// <param name="body">The generated page body.</param>
    private static IResult Page(string title, string body) => Results.Content(
        $"""<!doctype html><html lang="en"><meta charset="utf-8"><meta name="referrer" content="strict-origin"><title>{title}</title><main><h1>{title}</h1>{body}</main></html>""",
        "text/html; charset=utf-8");

    /// <summary>
    /// Builds the read-only landing page for a confirmation or unsubscribe link.
    /// </summary>
    /// <param name="title">The display title.</param>
    /// <param name="token">The opaque mailbox action token.</param>
    private static IResult Form(string title, string token) => token.Length != 64 ? Results.BadRequest() : Results.Content(
        $"""<!doctype html><html lang="en"><meta charset="utf-8"><meta name="referrer" content="strict-origin"><title>{title}</title><form method="post"><input type="hidden" name="token" value="{WebUtility.HtmlEncode(token)}"><button>{title}</button></form></html>""",
        "text/html; charset=utf-8");

    /// <summary>
    /// Reads a mailbox action token from a link, form, or JSON request.
    /// </summary>
    /// <param name="http">The current HTTP request context.</param>
    /// <param name="ct">The operation cancellation token.</param>
    private static async Task<string> TokenAsync(HttpContext http, CancellationToken ct)
    {
        if (http.Request.Query.TryGetValue("token", out var token))
        {
            return token.ToString();
        }
        if (http.Request.HasFormContentType)
        {
            return (await http.Request.ReadFormAsync(ct))["token"].ToString();
        }
        return (await http.Request.ReadFromJsonAsync<TokenBody>(ct))?.Token ?? "";
    }

    /// <summary>
    /// Carries the mailbox action token.
    /// </summary>
    /// <param name="Token">The opaque mailbox action token.</param>
    private sealed record TokenBody(string Token);
    /// <summary>
    /// Carries the mailbox owner’s requested preferences.
    /// </summary>
    /// <param name="Token">The opaque mailbox action token.</param>
    /// <param name="Lists">The selected website list identifiers.</param>
    /// <param name="MarketingOptOut">Whether to block all website marketing.</param>
    private sealed record PreferenceChange(string Token, string[] Lists, bool MarketingOptOut);
}
