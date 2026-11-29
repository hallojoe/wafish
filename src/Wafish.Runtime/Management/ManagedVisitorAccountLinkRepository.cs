using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Wafish.Storage;
namespace Wafish.Runtime.Management;

/// <summary>
/// Reads and writes persisted managed visitor account link data.
/// </summary>
/// <param name="options">The options included in this managed visitor account link.</param>
public sealed class ManagedVisitorAccountLinkRepository(ManagedGatewayOptions options) : IVisitorAccountLinkRepository
{
    /// <inheritdoc/>
    public async Task<VisitorAccountSnapshot?> ReadAsync(string site, string account, CancellationToken cancellationToken = default)
    {
        var result = await SendAsync<VisitorAccountSnapshot>("read", new VisitorAccountLookup(site, account), cancellationToken);
        if (result != null)
        {
            Validate(result, site, account);
        }

        return result;
    }

    /// <inheritdoc/>
    public async Task<VisitorAccountMutationResult> ApplyAsync(VisitorAccountMutation mutation, CancellationToken cancellationToken = default)
    {
        var result = await SendAsync<VisitorAccountMutationResult>("change", mutation, cancellationToken)
            ?? throw new HttpRequestException("Missing controller account outcome.");
        if (!Enum.IsDefined(result.Outcome) || result.Outcome == VisitorAccountMutationOutcome.Applied && result.Snapshot == null)
        {
            throw new HttpRequestException("Invalid controller account outcome.");
        }

        if (result.Snapshot != null)
        {
            Validate(result.Snapshot, mutation.Site, mutation.Account);
        }

        return result;
    }

    /// <summary>
    /// Checks the supplied result before it is used by managed visitor account link.
    /// </summary>
    /// <param name="result">The result to check before use.</param>
    /// <param name="site">The site to check before use.</param>
    /// <param name="account">The account to check before use.</param>
    private static void Validate(VisitorAccountSnapshot result, string site, string account)
    {
        if (result.Account == null || result.Account.Id != account || result.Account.Site != site || result.Account.Revision is < 1 or > 9007199254740991 ||
            result.Identities is not { Length: >= 1 and <= 16 } || result.Identities.Any(i => i == null || i.Site != site))
        {
            throw new HttpRequestException("Invalid controller account snapshot.");
        }

        foreach (var identity in result.Identities)
        {
            VisitorIdentityRules.Validate(identity);
        }
    }

    /// <summary>
    /// Sends managed visitor account link to its target.
    /// </summary>
    /// <param name="operation">The operation used for managed visitor account link.</param>
    /// <param name="request">The request used for managed visitor account link.</param>
    /// <param name="token">A token that cancels the operation.</param>
    private async Task<T?> SendAsync<T>(string operation, object request, CancellationToken token)
    {
        using var certificate = options.ClientCertificate();
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        handler.ClientCertificates.Add(certificate);
        if (options.ControllerTrustRoots.Length > 0)
        {
            handler.ServerCertificateCustomValidationCallback = (_, server, chain, errors) => ManagedGatewayWorker.ValidateServer(server, chain, errors, options);
        }

        using var client = new HttpClient(handler) { BaseAddress = options.Controller, Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 65536 };
        using var response = await client.PostAsJsonAsync("_wafish/management/v1/gateways/" + options.GatewayId + "/accounts/" + operation, request, ManagedConfigurationRules.Json, token);
        if (response.StatusCode == HttpStatusCode.NotFound && operation == "read")
        {
            return default;
        }

        response.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<T>(await response.Content.ReadAsByteArrayAsync(token), ManagedConfigurationRules.Json);
    }
}
