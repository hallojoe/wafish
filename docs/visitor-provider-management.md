# Visitor provider management

Enable `Gateway:ExternalLogin:EnableLiveProviders` on each combined host or managed gateway.
Website IDs, HTTPS origins, cookie settings, API targets, and key storage remain startup configuration.
Provider settings can change without restarting the gateway. Existing static registration remains the default.

Register the protected management API explicitly:

```csharp
services.AddWafishVisitorProviderAdministration();
```

`MapWafishAdministration()` maps the combined-host API. The scope is `local`.
The React console adds **Settings → Visitor providers** when management is registered.
Import startup profiles once. Edit providers, save the draft, validate it, and activate it.
Disabling and deleting providers are draft changes until activation.
The editor stores credential references. Enter credentials in host configuration or the host's secret store.
Never paste client secrets into provider JSON.

## Deployment groups

Register controller imports explicitly. Do not register external login on the controller itself.

```csharp
services.AddWafishController();
services.AddWafishVisitorProviderAdministration(new()
{
    StartupProfiles = new()
    {
        ["production"] = [new("website", "https://example.com",
            [new() { Id = "github", Type = "GitHub",
                ClientIdReference = "Credentials:GitHub:ClientId",
                ClientSecretReference = "Credentials:GitHub:ClientSecret" }])]
    }
});
services.AddWafishReactUi();
```

Call `MapWafishController()` and `MapWafishReactUi()` on the controller.
Publish the group's initial route configuration before activating providers.
Select the deployment group and explicit rollout targets in the console.
Each gateway resolves its own credentials. The controller stores references only.
Gateway startup websites must match the imported IDs and origins.
Managed gateways accept provider changes only through their controller configuration.

## API and revisions

All routes use the administration prefix, shown here as `/ops`.
Every operation requires `CredentialManagement`, including reads.
JSON bodies and the existing administration authentication are required.

| Method | Route | Body |
|---|---|---|
| GET | `/ops/api/visitor-providers/{scope}` | None. Returns persisted profiles and active observations. |
| POST | `.../{scope}/import` | `expectedRevision: 0` |
| PUT | `.../{scope}` | `expectedRevision`, `sites` with complete provider arrays |
| POST | `.../{scope}/validate` | `expectedRevision`, `sites` |
| POST | `.../{scope}/activate` | `expectedRevision`; controller also requires `expectedControllerRevision` and explicit `targets` |

Creation adds a provider to the site's array. Deletion removes it. Disabling sets `enabled: false`.
Validation checks structure on controllers and resolves credentials on combined hosts.
Gateways validate credentials before accepting a controller revision.
Conflicts return 409. Invalid profiles return 400. Rejected drafts remain editable.
The API uses compare-and-swap storage and records bounded audit metadata atomically.

Persistence precedes publication. A controller publication conflict can leave desired state ahead of published state.
Read both revisions, then retry activation with current revisions.
The console displays gateway desired, downloaded, and active revisions separately.
A failed gateway activation retains its previous provider generation and route configuration.
Restart restores persisted generations. Unavailable desired credentials use the newest valid retained generation.
If none can load, startup fails. It does not silently return to an obsolete startup profile.

## Identity and callback rules

Each activation creates an immutable generation. Pending callbacks retain their original credentials for 20 minutes.
Active requests retain resource leases during replacement and shutdown.
Keep old credential references available during that interval.
At most eight persisted generations are retained. Activation rejects excess pending history.
Disabled or deleted providers cannot complete callbacks, even from retained generations.
Credential-secret rotation preserves visitor identity. Provider identity changes invalidate sessions.
Re-enabling a disabled provider creates a new session identity epoch; old sessions cannot return.
Changing client identity, authority, scopes, provider type, or website identity requires fresh authentication.

Live provider callback paths remain unchanged. GitHub needs no Keycloak instance.
The GitHub application callback remains `https://example.com/_wafish/auth/callback/website/github`.
Provider rollback uses a new draft and activation. Do not replay older provider revisions directly.
