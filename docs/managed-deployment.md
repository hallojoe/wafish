# Controller and managed gateways

Use one controller and multiple managed gateways. Enrollment assigns each gateway to one deployment group.
Combined hosts and existing single-process port modes remain supported.

The controller owns configuration, enrollment, rollout assignments, and audit records in SQLite.
Gateway SQLite stores local operational data. A separate local file holds the last successfully activated managed configuration.
Private credentials, provider credentials, signing keys, and client certificates remain gateway-owned.

## Controller host

Reference `Wafish.Administration` and `Wafish.Storage.Sqlite`.

```csharp
using Wafish.Administration;
using Wafish.Administration.Management;
using Wafish.Dashboard.Infrastructure;
using Wafish.Storage.Sqlite;

builder.Services.AddWafishStorage();
builder.Services.AddWafishController(options =>
{
    options.RoutePrefix = "ops";
    options.Auth.AuthMode = DashboardAuthMode.ApiKey;
    options.Auth.ApiKey = builder.Configuration["CONTROLLER_ADMIN_KEY"];
});
var app = builder.Build();
app.MapWafishController();
app.Run();
```

Configure Kestrel HTTPS with an infrastructure-issued server certificate.
Set `ClientCertificateMode.AllowCertificate` and validate client chains against the infrastructure CA.
Enable certificate revocation checking where the CA supplies revocation information.
Management endpoints require a presented client certificate, even though operator endpoints permit other authentication methods.
Do not install permissive certificate validation or trust client-certificate headers from arbitrary callers.
The controller does not issue certificates. Install private CA trust through infrastructure configuration.

Controller registration excludes YARP, proxy endpoints, local runtime startup, and unrelated dashboard controllers.
Existing authentication entrypoints remain available. Do not combine controller and gateway registration in one process.

## Gateway host

Reference `Wafish.Runtime` and `Wafish.Storage.Sqlite`.

```csharp
using System.Security.Cryptography.X509Certificates;
using Wafish.Runtime;
using Wafish.Runtime.Management;
using Wafish.Storage.Sqlite;

builder.Services.AddWafishStorage();
builder.Services.AddWafishManagedGateway(new()
{
    Controller = new Uri("https://controller.example.com/"),
    GatewayId = "edge-one",
    Group = "production",
    StateDirectory = "/var/lib/wafish/managed",
    ClientCertificate = () => X509CertificateLoader.LoadPkcs12FromFile(
        builder.Configuration["GATEWAY_CERTIFICATE_PATH"]!,
        builder.Configuration["GATEWAY_CERTIFICATE_PASSWORD"])
});
var app = builder.Build();
app.UseWafishRuntime();
app.MapWafishProxy();
app.MapHealthChecks("/ready");
app.Run();
```

The certificate callback returns a fresh certificate with its private key. The gateway disposes it after each poll.
Rotation can replace the source file without restarting the gateway.
`ControllerTrustRoots` supports infrastructure-owned private CAs. System trust is the default.
Hostname checks remain mandatory. Revocation checking defaults to `Online` for explicit private roots.

Polling uses HTTPS, client certificates, a 20-second request timeout, and no redirects.
The default interval is 10 seconds; allowed intervals are 1–300 seconds.
Only the latest status is queued. Outages cannot accumulate unbounded telemetry.
All reports identify their authenticated gateway and include desired, downloaded, and active revisions.

## Operator API

Routes below use the configured prefix. Operations require authentication and the specified permission.
Writes require JSON. Cross-origin browser writes are rejected.

| Endpoint | Permission | Purpose |
| --- | --- | --- |
| `GET /ops/api/fleet` | Read | Configuration, enrollment, revisions, and latest reports. |
| `GET /ops/api/fleet/status` | Read | Per-gateway connectivity and partial deployment groups. |
| `GET /ops/api/fleet/audit` | Read | Most recent 2,000 configuration audit records. |
| `POST /ops/api/fleet/enroll` | CredentialManagement | Enroll, rotate certificates, revoke, or restore a gateway. |
| `POST /ops/api/fleet/publish` | ConfigurationWrite | Publish a new group revision and choose its initial targets. |
| `POST /ops/api/fleet/rollout` | ConfigurationWrite | Assign the latest group revision to explicit targets. |

Read the controller revision before writing. Every write includes `expectedRevision`.
A stale revision returns HTTP 409 with `outcome: Conflict`.
Configuration writes and their audit entries commit together. Status reports use separate optimistic revisions.
Polling does not rewrite configuration or invalidate operator drafts.

Enrollment example:

```json
{
  "expectedRevision": 0,
  "id": "edge-one",
  "group": "production",
  "certificates": ["SHA256_CERTIFICATE_FINGERPRINT_AS_64_HEX_CHARACTERS"],
  "revoked": false
}
```

Use the SHA256 fingerprint of the complete leaf certificate. The leaf must have the client-authentication EKU.
Enrollment accepts at most two fingerprints. Add the new fingerprint, replace the gateway certificate, then remove the old fingerprint.
One certificate cannot identify multiple gateways. A gateway identity cannot move between groups.
Revocation immediately denies subsequent management operations. Existing proxy traffic continues with local configuration.
Infrastructure must stop a gateway when traffic itself must cease.

Publication example:

```json
{
  "expectedRevision": 1,
  "group": "production",
  "targets": ["edge-one"],
  "configuration": {
    "protocol": 1,
    "schema": 1,
    "routes": [{"routeId":"site","clusterId":"site","match":{"path":"/{**path}"}}],
    "clusters": [{"clusterId":"site","destinations":{"one":{"address":"https://site.internal/"}}}],
    "bindings": []
  }
}
```

Use one gateway as the canary. After its active revision matches the desired revision, roll out to explicit remaining targets.
An empty target list stores a draft revision without changing gateways.
Rollback publishes previous configuration as a new revision. Old revision numbers are never reassigned.

Payloads include native YARP routes, clusters, and plugin bindings. Schemas and installed plugins are validated on each gateway.
Optional `routeUids` and `clusterUids` map stable 32-character hexadecimal UIDs to names.
Retain these maps when renaming objects. Omitted maps derive initial UIDs from names.
Bindings can use stable UIDs. Their named scope must agree with the corresponding map.
Host-installed plugins and local secret resolvers remain prerequisites.
Literal credential fields and URL credentials are rejected. Use supported gateway-local secret references.
Do not put secrets in arbitrary metadata, custom headers, or custom plugin fields.

## Activation and recovery

The controller validates structure, bounds, references, and target membership before publication.
Gateways compile plugin bindings, validate native YARP configuration, and check prepared runtime health before activation.
Rejected updates leave the active snapshot unchanged. Downloaded and active revisions remain distinct.
Successful activation saves `managed-active.json` through a flushed temporary file and atomic replacement.
A disk failure retains active traffic and retries persistence; status reports `storage-failed`.
A restart uses the last successfully saved, validated configuration. Missing or invalid recovery data fails readiness.
No remote controller is required to continue serving that configuration.

Observation revisions reject delayed reports. A gateway recovers its observation revision through the authenticated state endpoint.
Status marks a gateway disconnected after 15 minutes without a successful report.
This threshold covers the maximum configured polling interval. Partial rollout remains visible while any gateway has another active revision.

Limits: 1 MiB configuration payload, 1,000 routes, 1,000 clusters, 4,000 bindings, 1,000 enrolled identities, and 100 groups.
Each group retains at most 20 revisions. Assigned and reported revisions are pinned until gateways move forward.
Total controller configuration is bounded to 32 MiB. Telemetry retains one report per gateway.

Controller high availability, certificate issuance, central request-log transport, and automatic rollout promotion are outside this delivery.

Managed configuration can declare `visitorSites` as an explicit website-origin allowlist for the controller account service.
See [visitor API tokens](visitor-api-tokens.md). Existing sessions retain resolved accounts during controller outages.

## On-demand inspection

The fleet console shows the latest enrollment status and revisions from the controller. Select a connected gateway and request a snapshot. The request expires after ten minutes. A completed snapshot remains available to its requesting operator for five minutes. The controller holds at most 64 requests in memory. A restart expires pending requests and results.

The gateway advertises inspection version 1 during its existing authenticated poll. A compatible controller supplies an inspection ID in its response. A separate collector posts the result using the gateway certificate. Older peers continue configuration polling. An operator can inspect gateway readiness, active route and cluster identifiers, plugin health, five-minute traffic statistics, and the latest 25 request timestamps, response codes, and durations. The gateway limits route, cluster, and plugin lists to 100 entries each. Credentials, request bodies, headers, and raw URLs stay on the gateway.

Open **Fleet → Deployments** to enroll gateways, rotate fingerprints, revoke access, publish a group revision, or assign the latest revision. Select one gateway for a canary. Review the controller name, target list, and expected revision before confirming. To roll back, load a retained revision and publish its configuration as a new revision. Use the credential management workspace for media source changes. A revision conflict keeps the draft available for comparison. Reload controller state before preparing a replacement change.

## Production rollout and recovery

1. Upgrade the controller and standalone gateways to versions that expose the console discovery API. Keep the embedded console available during rollout.
2. Deploy the standalone console with its trusted target inventory. Configure a dedicated hostname and a TLS certificate for each browser origin.
3. Register the controller and standalone gateway targets. Configure passkey relying-party IDs and allowed origins before enrolling authenticators.
4. Upgrade managed gateways one at a time. Compare desired, downloaded, and active revisions after each upgrade. Older gateways can receive deployments while inspection shows unsupported.
5. Verify one managed gateway through its controller. Restrict the managed gateway network to outbound controller access and its required proxy destinations.
6. If a gateway rejects a change, compare the active revisions, correct the configuration, and publish a new revision. During a controller outage, gateways use their last saved active configuration.

Run `python3 scripts/test-console-fleet.py` with .NET 10, Node.js 24, Podman, OpenSSL, and curl. It creates isolated operator and gateway networks and removes its containers and certificates afterward. The fixture uses a temporary CA without a revocation service. Production hosts should use their infrastructure CA and revocation policy.

An inspection result belongs to the authenticated operator that requested it. Operators sharing the controller API key share one identity. Configure individual named operator accounts when separate ownership and attribution are required.
