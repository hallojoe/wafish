using Azure;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Wafish.Plugin.Media.AzureBlob;

/// <summary>
/// Adds Microsoft Entra authenticated blob storage to the media provider catalog.
/// </summary>
public static class AzureBlobMediaRegistration
{
    /// <summary>
    /// Register the Azure Blob media provider.
    /// </summary>
    /// <param name="services">The gateway service collection.</param>
    public static IServiceCollection AddWafishAzureBlobMedia(this IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaProvider, AzureBlobMediaProvider>());
        return services;
    }
}

/// <summary>
/// Builds an Azure Blob origin from one host profile.
/// </summary>
internal sealed class AzureBlobMediaProvider : IMediaProvider
{
    public string Kind => "AzureBlob";

    /// <inheritdoc/>
    public IMediaOrigin Connect(IConfigurationSection profile, IConfiguration configuration)
    {
        var endpoint = MediaCatalog.HttpsEndpoint(profile["Endpoint"]);
        var container = profile["Container"] ?? "";
        if (container.Length is < 3 or > 63 || container.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')))
        {
            throw new ArgumentException("Invalid Azure Blob container name.");
        }
        var options = new DefaultAzureCredentialOptions();
        if (profile["ClientId"] is { Length: > 0 } clientId)
        {
            options.ManagedIdentityClientId = clientId;
            options.WorkloadIdentityClientId = clientId;
        }
        var credential = new DefaultAzureCredential(options);
        return new AzureBlobOrigin(new BlobServiceClient(endpoint, credential), container);
    }
}

/// <summary>
/// Pins range reads to a blob ETag and signs read-only blob URLs.
/// </summary>
internal sealed class AzureBlobOrigin(BlobServiceClient service, string container) : IMediaOrigin
{
    private BlobClient Blob(string key) => service.GetBlobContainerClient(container).GetBlobClient(key);

    /// <inheritdoc/>
    public async Task<MediaProperties> DescribeAsync(string key, CancellationToken token)
    {
        var response = await CallAsync(() => Blob(key).GetPropertiesAsync(cancellationToken: token));
        var value = response.Value;
        return new(value.ContentLength, value.ContentType ?? "application/octet-stream", value.ETag.ToString(), value.LastModified);
    }

    /// <inheritdoc/>
    public async Task<Stream> OpenAsync(string key, string etag, long offset, long count, CancellationToken token)
    {
        var response = await CallAsync(() => Blob(key).DownloadStreamingAsync(new BlobDownloadOptions
        {
            Range = new HttpRange(offset, count), Conditions = new BlobRequestConditions { IfMatch = new ETag(etag) }
        }, token));
        return response.Value.Content;
    }

    /// <inheritdoc/>
    public async Task<Uri> SignAsync(string key, string method, DateTimeOffset expires, CancellationToken token)
    {
        var delegation = (await CallAsync(() => service.GetUserDelegationKeyAsync(expires.AddMinutes(-10), expires, token))).Value;
        var until = expires < delegation.SignedExpiresOn ? expires : delegation.SignedExpiresOn;
        var signature = new BlobSasBuilder { BlobContainerName = container, BlobName = key, Resource = "b", ExpiresOn = until, Protocol = SasProtocol.Https };
        signature.SetPermissions(BlobSasPermissions.Read);
        return Blob(key).GenerateUserDelegationSasUri(signature, delegation);
    }

    private static async Task<T> CallAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation();
        }
        catch (RequestFailedException error)
        {
            throw new MediaOriginException(error.Status switch { 404 => 404, 412 => 412, 416 => 416, 429 or 503 => 503, _ => 502 });
        }
        catch (AuthenticationFailedException)
        {
            throw new MediaOriginException(502);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}
