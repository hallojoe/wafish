using Amazon;
using Amazon.Runtime;
using Amazon.Runtime.Credentials;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Wafish.Plugin.Media.S3;

/// <summary>
/// Adds AWS S3 and compatible object stores to the media provider catalog.
/// </summary>
public static class S3MediaRegistration
{
    /// <summary>
    /// Register the S3 media provider.
    /// </summary>
    /// <param name="services">The gateway service collection.</param>
    public static IServiceCollection AddWafishS3Media(this IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaProvider, S3MediaProvider>());
        return services;
    }
}

/// <summary>
/// Builds an S3 origin from one host profile.
/// </summary>
internal sealed class S3MediaProvider : IMediaProvider
{
    public string Kind => "S3";

    /// <inheritdoc/>
    public IMediaOrigin Connect(IConfigurationSection profile, IConfiguration configuration)
    {
        var region = profile["Region"] ?? throw new ArgumentException("S3 requires a signing region.");
        var bucket = profile["Bucket"] ?? throw new ArgumentException("S3 requires a bucket.");
        if (bucket.Length is < 3 or > 63 || bucket.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '.')))
        {
            throw new ArgumentException("Invalid S3 bucket name.");
        }
        var options = new AmazonS3Config { RegionEndpoint = RegionEndpoint.GetBySystemName(region), ForcePathStyle = profile.GetValue<bool>("ForcePathStyle") };
        if (profile["Endpoint"] is { } endpoint)
        {
            options.ServiceURL = MediaCatalog.HttpsEndpoint(endpoint).AbsoluteUri;
            options.AuthenticationRegion = region;
        }

        var access = profile["AccessKeyReference"];
        var secret = profile["SecretKeyReference"];
        if (access == null && secret == null)
        {
            return new S3Origin(new AmazonS3Client(options), bucket, options);
        }
        if (string.IsNullOrEmpty(access) || string.IsNullOrEmpty(secret) ||
            string.IsNullOrEmpty(configuration[access]) || string.IsNullOrEmpty(configuration[secret]))
        {
            throw new ArgumentException("Both S3 credential references must resolve on this gateway.");
        }
        var credentials = new BasicAWSCredentials(configuration[access], configuration[secret]);
        return new S3Origin(new AmazonS3Client(credentials, options), bucket);
    }
}

/// <summary>
/// Issues signed storage operations for one S3 bucket.
/// </summary>
internal sealed class S3Origin(IAmazonS3 client, string bucket, AmazonS3Config? workload = null) : IMediaOrigin
{
    /// <inheritdoc/>
    public async Task<MediaProperties> DescribeAsync(string key, CancellationToken token)
    {
        var value = await CallAsync(() => client.GetObjectMetadataAsync(bucket, key, token));
        return new(value.Headers.ContentLength, value.Headers.ContentType ?? "application/octet-stream", value.ETag,
            value.LastModified ?? throw new MediaOriginException(502));
    }

    /// <inheritdoc/>
    public async Task<Stream> OpenAsync(string key, string etag, long offset, long count, CancellationToken token)
    {
        var value = await CallAsync(() => client.GetObjectAsync(new GetObjectRequest
        {
            BucketName = bucket, Key = key, EtagToMatch = etag, ByteRange = new ByteRange(offset, offset + count - 1)
        }, token));
        return value.ResponseStream;
    }

    /// <inheritdoc/>
    public async Task<Uri> SignAsync(string key, string method, DateTimeOffset expires, CancellationToken token)
    {
        if (workload != null)
        {
            var credentials = await CallAsync(() => DefaultAWSCredentialsIdentityResolver.GetCredentialsAsync(workload).WaitAsync(token));
            await CallAsync(() => credentials.GetCredentialsAsync().WaitAsync(token));
            if (credentials.Expiration is { } end && end < expires)
            {
                expires = end;
            }
        }
        var link = await CallAsync(() => client.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = bucket, Key = key, Verb = method == "HEAD" ? HttpVerb.HEAD : HttpVerb.GET,
            Expires = expires.UtcDateTime, Protocol = Protocol.HTTPS
        }).WaitAsync(token));
        return new Uri(link);
    }

    private static async Task<T> CallAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation();
        }
        catch (AmazonServiceException error)
        {
            throw new MediaOriginException((int)error.StatusCode switch { 404 => 404, 412 => 412, 416 => 416, 429 or 503 => 503, _ => 502 });
        }
        catch (AmazonClientException)
        {
            throw new MediaOriginException(502);
        }
    }

    /// <inheritdoc/>
    public void Dispose() => client.Dispose();
}
