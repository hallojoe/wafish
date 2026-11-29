using System.Net.Http.Json;
using System.Text.Json;
using Wafish.Storage;

namespace Wafish.Runtime.Management;

/// <summary>
/// Managed gateways resolve new identities through their enrolled deployment group.
/// </summary>
/// <param name="options">The options included in this managed visitor account.</param>
public sealed class ManagedVisitorAccountRepository(ManagedGatewayOptions options) : IVisitorAccountRepository
{
    /// <inheritdoc/>
    public async Task<VisitorAccount> ResolveAsync(VisitorIdentity identity, CancellationToken cancellationToken = default)
    {
        VisitorIdentityRules.Validate(identity);
        using var certificate = options.ClientCertificate();
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        handler.ClientCertificates.Add(certificate);
        if (options.ControllerTrustRoots.Length > 0)
        {
            handler.ServerCertificateCustomValidationCallback = (_, server, chain, errors) => ManagedGatewayWorker.ValidateServer(server, chain, errors, options);
        }

        using var client = new HttpClient(handler) { BaseAddress = options.Controller, Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 8192 };
        using var response = await client.PostAsJsonAsync("_wafish/management/v1/gateways/" + options.GatewayId + "/accounts/resolve", identity, ManagedConfigurationRules.Json, cancellationToken);
        response.EnsureSuccessStatusCode();
        var account = JsonSerializer.Deserialize<VisitorAccount>(await response.Content.ReadAsByteArrayAsync(cancellationToken), ManagedConfigurationRules.Json);
        if (account == null || !VisitorIdentityRules.AccountId(account.Id) || account.Site != identity.Site || account.Revision < 1)
        {
            throw new HttpRequestException("Invalid controller identity response.");
        }

        return account;
    }
}
