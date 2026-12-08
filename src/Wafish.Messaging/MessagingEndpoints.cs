using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Wafish.Messaging;

/// <summary>
/// Maps website-scoped trusted submission and status endpoints.
/// </summary>
public static class MessagingEndpoints
{
    /// <summary>
    /// Enables the App endpoints on a host that explicitly registered Messaging.
    /// </summary>
    /// <param name="endpoints">The gateway endpoint builder.</param>
    public static void MapWafishMessaging(this IEndpointRouteBuilder endpoints)
    {
        var store = endpoints.ServiceProvider.GetRequiredService<MessagingStore>();
        if (store.Websites.Count == 0)
        {
            return;
        }

        SubscriptionEndpoints.Map(endpoints, store);
        var group = endpoints.MapGroup("/_wafish/messaging/transactional");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var origin = http.Request.Scheme + "://" + http.Request.Host;
            var site = store.Websites.FirstOrDefault(entry => string.Equals(entry.Value.Origin, origin, StringComparison.OrdinalIgnoreCase));
            if (site.Value == null)
            {
                return Results.NotFound();
            }

            var client = http.Request.Headers["X-Wafish-Client"].ToString();
            if (!site.Value.Clients.TryGetValue(client, out var settings) || http.Request.Headers.Origin.Count != 0)
            {
                return Results.Unauthorized();
            }

            var secret = http.RequestServices.GetRequiredService<IConfiguration>()[settings.SecretReference];
            var header = http.Request.Headers.Authorization.ToString();
            if (secret is not { Length: >= 32 } || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
                !CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(secret)),
                    SHA256.HashData(Encoding.UTF8.GetBytes(header[7..]))))
            {
                return Results.Unauthorized();
            }

            http.Items[typeof(MessagingWebsite)] = site.Key;
            try
            {
                return await next(context);
            }
            catch (MessagingConflictException)
            {
                return Results.Conflict();
            }
            catch (UnauthorizedAccessException)
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (ArgumentException)
            {
                return Results.BadRequest();
            }
        });

        group.MapPost("/", async (HttpContext http, EmailRequest request, TransactionalEmail service, CancellationToken ct) =>
        {
            var receipt = await service.SubmitAsync((string)http.Items[typeof(MessagingWebsite)]!, http.Request.Headers["X-Wafish-Client"].ToString(), request, ct);
            return Results.Accepted(http.Request.PathBase + "/_wafish/messaging/transactional/" + receipt.Id, receipt);
        });
        group.MapPost("/contacts", async (HttpContext http, ContactImport input, Subscriptions subscriptions, CancellationToken ct) =>
        {
            var site = (string)http.Items[typeof(MessagingWebsite)]!;
            var client = http.Request.Headers["X-Wafish-Client"].ToString();
            if (!store.Websites[site].Clients[client].CanImportContacts)
            {
                return Results.StatusCode(403);
            }
            if (string.IsNullOrWhiteSpace(input.Permission))
            {
                return Results.BadRequest();
            }
            await subscriptions.ImportAsync(site, input.Email, input.Lists, client + ": " + input.Permission, ct);
            return Results.NoContent();
        });
        group.MapGet("/{id:guid}", async (HttpContext http, Guid id, TransactionalEmail service, CancellationToken ct) =>
        {
            var receipt = await service.StatusAsync((string)http.Items[typeof(MessagingWebsite)]!, http.Request.Headers["X-Wafish-Client"].ToString(), id, ct);
            return receipt == null ? Results.NotFound() : Results.Ok(receipt);
        });
    }

    /// <summary>
    /// Carries a trusted application’s recorded permission and memberships.
    /// </summary>
    /// <param name="Email">The destination mailbox.</param>
    /// <param name="Lists">The selected website list identifiers.</param>
    /// <param name="Permission">The recorded permission evidence.</param>
    private sealed record ContactImport(string Email, string[] Lists, string Permission);
}
