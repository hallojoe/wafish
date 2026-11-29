using Azure.Core;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Amazon.S3;
using Amazon.S3.Model;
using Azure.Storage.Blobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Plugin.Media;
using Wafish.Plugin.Media.AzureBlob;
using Wafish.Plugin.Media.S3;

internal static partial class MediaChecks
{
    private static async Task ProviderCasesAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Media: independent provider registration and host-only credential validation", () =>
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gateway:Media:Profiles:aws:Provider"] = "S3",
                ["Gateway:Media:Profiles:aws:Region"] = "us-east-1",
                ["Gateway:Media:Profiles:aws:Bucket"] = "catalog",
                ["Gateway:Media:Profiles:azure:Provider"] = "AzureBlob",
                ["Gateway:Media:Profiles:azure:Endpoint"] = "https://example.blob.core.windows.net/",
                ["Gateway:Media:Profiles:azure:Container"] = "catalog"
            }).Build();
            using var services = new ServiceCollection().AddSingleton<IConfiguration>(configuration)
                .AddWafishMedia().AddWafishAzureBlobMedia().AddWafishS3Media().BuildServiceProvider();
            var catalog = services.GetRequiredService<MediaCatalog>();
            Check(catalog.Profiles.Count() == 2, "Missing storage profile.");
            foreach (var url in new[] { "http://storage.test", "https://storage.test/path", "https://storage.test/?sig=x", "https://user@storage.test" })
            {
                try
                {
                    MediaCatalog.HttpsEndpoint(url);
                    throw new InvalidOperationException("Accepted an unsafe storage origin.");
                }
                catch (ArgumentException) { }
            }
            return Task.CompletedTask;
        });

        if (Environment.GetEnvironmentVariable("WAFISH_MEDIA_S3_EMULATOR") is { Length: > 0 } endpoint)
        {
            await run("Media: S3 emulator reads ranges and verifies a signed download", async () =>
            {
                var bucket = "wafish-" + Guid.NewGuid().ToString("N");
                var config = new AmazonS3Config { ServiceURL = endpoint, ForcePathStyle = true, AuthenticationRegion = "us-east-1" };
                var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["s3:Endpoint"] = endpoint, ["s3:Bucket"] = bucket, ["s3:ForcePathStyle"] = "true",
                    ["s3:Region"] = "us-east-1", ["s3:AccessKeyReference"] = "access", ["s3:SecretKeyReference"] = "secret",
                    ["access"] = Environment.GetEnvironmentVariable("WAFISH_MEDIA_TEST_ACCESS"),
                    ["secret"] = Environment.GetEnvironmentVariable("WAFISH_MEDIA_TEST_SECRET")
                }).Build();
                using var s3 = new AmazonS3Client(settings["access"], settings["secret"], config);
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket, UseClientRegion = false });
                const string key = "nested/café one.txt";
                try
                {
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = "sample" });
                    var provider = new S3MediaProvider();
                    using var origin = provider.Connect(settings.GetSection("s3"), settings);
                    await VerifyOriginAsync(origin, key, true);
                    settings["s3:AccessKeyReference"] = null;
                    settings["s3:SecretKeyReference"] = null;
                    using var workload = provider.Connect(settings.GetSection("s3"), settings);
                    await VerifyOriginAsync(workload, key, true);
                }
                finally
                {
                    await s3.DeleteObjectAsync(bucket, key);
                    await s3.DeleteBucketAsync(bucket);
                }
            });
        }
        if (Environment.GetEnvironmentVariable("WAFISH_MEDIA_AZURITE") is { Length: > 0 } connection)
        {
            await run("Media: Azurite reads byte ranges and verifies user delegation SAS links", async () =>
            {
                var service = new BlobServiceClient(connection);
                var name = "wafish-" + Guid.NewGuid().ToString("N");
                var container = service.GetBlobContainerClient(name);
                await container.CreateAsync();
                try
                {
                    const string key = "nested/café one.txt";
                    await container.GetBlobClient(key).UploadAsync(BinaryData.FromString("sample"));
                    // Azurite basic OAuth accepts a locally issued fixture token on its TLS endpoint.
                    var now = DateTime.UtcNow;
                    var tenant = Guid.NewGuid().ToString();
                    var jwt = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                    {
                        Issuer = $"https://sts.windows.net/{tenant}/", Audience = "https://storage.azure.com",
                        NotBefore = now.AddMinutes(-1), IssuedAt = now, Expires = now.AddMinutes(10),
                        Claims = new Dictionary<string, object> { ["tid"] = tenant, ["oid"] = Guid.NewGuid().ToString() }
                    });
                    var credential = DelegatedTokenCredential.Create((_, _) => new AccessToken(jwt, now.AddMinutes(10)));
                    using var origin = new AzureBlobOrigin(new BlobServiceClient(service.Uri, credential), name);
                    await VerifyOriginAsync(origin, key, true);
                    var expires = DateTimeOffset.UtcNow.AddSeconds(2);
                    var expiring = await origin.SignAsync(key, "GET", expires, default);
                    await Task.Delay(TimeSpan.FromSeconds(3));
                    using var http = new HttpClient();
                    using var expired = await http.GetAsync(expiring);
                    Check((int)expired.StatusCode == 403, "Expired SAS permitted a download.");
                }
                finally
                {
                    await container.DeleteAsync();
                }
            });
        }
        if (Environment.GetEnvironmentVariable("WAFISH_MEDIA_LIVE_SOURCE") is { Length: > 0 } source)
        {
            await run("Media: cloud workload identity reads an existing object and signs a download", async () =>
            {
                var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
                using var services = new ServiceCollection().AddSingleton<IConfiguration>(configuration)
                    .AddWafishMedia().AddWafishS3Media().AddWafishAzureBlobMedia().BuildServiceProvider();
                var catalog = services.GetRequiredService<MediaCatalog>();
                var entry = catalog.Resolve(source);
                var key = Environment.GetEnvironmentVariable("WAFISH_MEDIA_LIVE_KEY");
                Check(MediaCatalog.ValidKey(key), "Supply an existing nonempty object key.");
                await VerifyOriginAsync(catalog.Origin(entry), catalog.ObjectKey(entry, key!), true);
            });
        }
    }

    private static async Task VerifyOriginAsync(IMediaOrigin origin, string key, bool sign)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var properties = await origin.DescribeAsync(key, deadline.Token);
        Check(properties.Length >= 2, "The sample object must contain at least two bytes.");
        await using var stream = await origin.OpenAsync(key, properties.ETag, 1, 1, deadline.Token);
        var buffer = new byte[2];
        Check(await stream.ReadAsync(buffer, deadline.Token) == 1 && await stream.ReadAsync(buffer.AsMemory(1), deadline.Token) == 0, "Incorrect range length.");
        if (sign)
        {
            var link = await origin.SignAsync(key, "GET", DateTimeOffset.UtcNow.AddMinutes(2), deadline.Token);
            using var http = new HttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, link);
            request.Headers.Range = new(1, 1);
            using var result = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            Check((int)result.StatusCode == 206 && (await result.Content.ReadAsByteArrayAsync(deadline.Token)).SequenceEqual(buffer.Take(1)),
                "Signed range download failed.");
        }
    }
}
