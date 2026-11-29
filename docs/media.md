# Serve media from Azure Blob Storage and S3

A media route serves one named source. Each source refers to a host profile. A profile fixes the storage endpoint, bucket or container, and optional root prefix. The website can keep the same URLs when the operator changes providers.

## Register the providers

Install `Wafish.Plugin.Media.AzureBlob` or `Wafish.Plugin.Media.S3` in the gateway host. Each includes the shared media package. Register both when the gateway uses both services.

```csharp
using Wafish.Plugin.Media;
using Wafish.Plugin.Media.AzureBlob;
using Wafish.Plugin.Media.S3;

builder.Services.AddWafishMedia()
    .AddWafishAzureBlobMedia()
    .AddWafishS3Media();
```

Use the normal Wafish runtime and console registration. Supply the following host settings.

```json
{
  "Gateway": {
    "Media": {
      "AllowManagedSources": true,
      "Profiles": {
        "product-blobs": {
          "Provider": "AzureBlob",
          "Endpoint": "https://YOUR-ACCOUNT.blob.core.windows.net",
          "Container": "products"
        },
        "press-bucket": {
          "Provider": "S3",
          "Region": "eu-west-1",
          "Bucket": "your-press-bucket",
          "RootPrefix": "published"
        }
      },
      "Sources": [
        { "Name": "catalog", "Profile": "product-blobs", "Prefix": "images" }
      ]
    }
  }
}
```

Azure uses the Azure Identity credential chain. For managed identity, grant **Storage Blob Data Reader** on the container. Signed redirects also require delegation-key permission at storage-account scope. Use the profile's optional `ClientId` for a user-assigned identity. [Azure delegation permissions](https://learn.microsoft.com/en-us/rest/api/storageservices/get-user-delegation-key)

AWS uses the SDK credential chain, including workload roles. Grant `s3:GetObject` on the permitted object prefix. For compatible storage, configure `Endpoint`, `Region`, and optionally `ForcePathStyle`. Set `AccessKeyReference` and `SecretKeyReference` to configuration keys when the provider requires fixed credentials. The gateway resolves these references locally. [S3 object access](https://docs.aws.amazon.com/AmazonS3/latest/API/API_GetObject.html)

## Configure two media routes

1. Open **Settings → Media sources**. The console lists `catalog` as a read-only host source.
2. Select **Add source**. Enter `press`, select `press-bucket`, and enter `releases` as the object prefix.
3. Select **Save draft**, **Validate draft**, then **Activate saved draft**. The console requires credential-management permission for these operations.
4. Open **Configuration → Routes → New route**. Name the route `catalog-media`. Clear **Cluster**. Under **Advanced JSON**, use the configuration below.
5. Open **Extensions → Bindings → New binding**. Select **Media delivery**, scope **Route**, and target `catalog-media`. Expand **Common fields**, select `catalog`, and choose **Stream through Wafish**. Save the binding.
6. Repeat for `press-media`, using path `/media/press/{**key}` and source `press`. Select **Signed redirect** for direct storage delivery.

```json
{
  "Order": -1,
  "Match": {
    "Hosts": ["www.example.com"],
    "Path": "/media/blobs/catalog/{**key}",
    "Methods": ["GET", "HEAD"]
  }
}
```

With this configuration, `/media/blobs/catalog/shoes/front.jpg` reads blob `images/shoes/front.jpg` in container `products`. A request for `/media/press/launch.pdf` reads S3 key `published/releases/launch.pdf`. Place each media route before any public catch-all. Keep each storage origin private.

### Visitor access and delivery

Bind visitor login or route authorization to the media route when access requires a session. The runtime checks access before opening an object or issuing a link. Protecting a website page alone leaves independently configured media routes accessible.

Streaming supports GET, HEAD, single byte ranges, ETags, and modification dates. Video players can seek without downloading the entire file. The gateway pins each origin read to the metadata ETag.

A signed redirect returns HTTP 307 with `Cache-Control: no-store`. Anyone holding the link can reuse it until expiry, including after logout. The default lifetime is five minutes. Credential expiry can shorten it. Clients must be able to reach the storage endpoint. [AWS presigned URL lifetime](https://docs.aws.amazon.com/AmazonS3/latest/userguide/using-presigned-url.html)

### Controller deployments

On the controller, set `Gateway:Media:AllowManagedSources` and declare each group's permitted profile names. Add any gateway-owned sources to `HostSources` for display and binding checks.

```json
{
  "Gateway": {
    "Media": {
      "AllowManagedSources": true,
      "Groups": {
        "production": {
          "Profiles": ["product-blobs", "press-bucket"],
          "HostSources": [
            { "Name": "catalog", "Profile": "product-blobs", "Prefix": "images" }
          ]
        }
      }
    }
  }
}
```

Register the providers and profiles on each gateway. Enable `AllowManagedSources` on each rollout target. Publish the group's initial route configuration. In **Settings → Media sources**, select the group, save the draft, validate it, and enter target gateway IDs before activation. Check each gateway's desired, downloaded, and active revisions. Gateways retain their previous configuration when they reject a revision.

Host sources work with the management flag disabled. Host settings take effect at startup. Operators can change separately named managed sources while the host runs.

## Verify delivery

Run the `media` regression group after a Release build. For the local emulator checks, install Moto 5.1.17 with its server extra, Azurite 3.38.0, and OpenSSL. Make `moto_server` and `azurite-blob` available on PATH.

```bash
dotnet build Wafish.slnx -c Release
python3 scripts/test-media-emulators.py
```

The script creates disposable loopback emulators, keys, and test objects. It removes them after the run. For live checks, configure the same host profiles through environment variables. Set `WAFISH_MEDIA_LIVE_SOURCE` and `WAFISH_MEDIA_LIVE_KEY` to an existing object containing at least two bytes. Run the following command separately for each provider. The live checks require read and signing permissions.

```bash
dotnet run --project tests/Wafish.Regression -c Release --no-build -- --group media
```

### Administration API

All paths below use the configured administration prefix. Use scope `local` on combined hosts or the deployment group on controllers.

| Method | Path | Permission |
|---|---|---|
| GET | `api/media-sources/{scope}` | CredentialManagement |
| GET | `api/media-sources/local/names` | Read, combined hosts only |
| POST | `api/media-sources/{scope}/draft` | CredentialManagement |
| POST | `api/media-sources/{scope}/validate` | CredentialManagement |
| POST | `api/media-sources/{scope}/activate` | CredentialManagement |

Draft and validation requests supply `expectedRevision` and the complete managed `sources` array. Activation supplies `expectedRevision`. Controllers also require `expectedControllerRevision` and explicit `targets`. A stale revision returns HTTP 409.
