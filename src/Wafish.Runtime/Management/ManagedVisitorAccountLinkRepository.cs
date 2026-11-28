using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Wafish.Storage;
namespace Wafish.Runtime.Management;

public sealed class ManagedVisitorAccountLinkRepository(ManagedGatewayOptions options) : IVisitorAccountLinkRepository
{
    public async Task<VisitorAccountSnapshot?> ReadAsync(string site, string account, CancellationToken cancellationToken = default)
    {
        var result = await SendAsync<VisitorAccountSnapshot>("read", new VisitorAccountLookup(site, account), cancellationToken);
        if (result != null) Validate(result, site, account);
        return result;
    }
    public async Task<VisitorAccountMutationResult> ApplyAsync(VisitorAccountMutation mutation, CancellationToken cancellationToken = default)
    {
        var result = await SendAsync<VisitorAccountMutationResult>("change", mutation, cancellationToken)
            ?? throw new HttpRequestException("Missing controller account outcome.");
        if (!Enum.IsDefined(result.Outcome) || result.Outcome == VisitorAccountMutationOutcome.Applied && result.Snapshot == null)
            throw new HttpRequestException("Invalid controller account outcome.");
        if (result.Snapshot != null) Validate(result.Snapshot, mutation.Site, mutation.Account);
        return result;
    }
    private static void Validate(VisitorAccountSnapshot result, string site, string account)
    {
        if (result.Account == null || result.Account.Id != account || result.Account.Site != site || result.Account.Revision is < 1 or > 9007199254740991 ||
            result.Identities is not { Length: >= 1 and <= 16 } || result.Identities.Any(i => i == null || i.Site != site))
            throw new HttpRequestException("Invalid controller account snapshot.");
        foreach (var identity in result.Identities) VisitorIdentityRules.Validate(identity);
    }
    private async Task<T?> SendAsync<T>(string operation, object request, CancellationToken token)
    {
        using var certificate = options.ClientCertificate();
        using var handler = new HttpClientHandler { AllowAutoRedirect = false }; handler.ClientCertificates.Add(certificate);
        if (options.ControllerTrustRoots.Length > 0) handler.ServerCertificateCustomValidationCallback = (_, server, chain, errors) => ManagedGatewayWorker.ValidateServer(server, chain, errors, options);
        using var client = new HttpClient(handler) { BaseAddress = options.Controller, Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 65536 };
        using var response = await client.PostAsJsonAsync("_wafish/management/v1/gateways/" + options.GatewayId + "/accounts/" + operation, request, ManagedConfigurationRules.Json, token);
        if (response.StatusCode == HttpStatusCode.NotFound && operation == "read") return default;
        response.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<T>(await response.Content.ReadAsByteArrayAsync(token), ManagedConfigurationRules.Json);
    }
}
