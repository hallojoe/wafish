# External login sample

This project runs three roles: a static website, a gateway, and a support API.
The optional Aspire profile also starts Keycloak and Redis.

## Direct GitHub profile

Create a GitHub OAuth application with these local URLs:

| Setting | URL |
| --- | --- |
| Homepage | `https://localhost:7443/` |
| Authorization callback | `https://localhost:7443/_wafish/auth/callback/website/github` |

Store its credentials in the AppHost's local user secrets:

```bash
dotnet user-secrets set "Parameters:github-client-id" "<client-id>" --project Wafish.AppHost
dotnet user-secrets set "Parameters:github-client-secret" "<client-secret>" --project Wafish.AppHost
EnableGitHubLogin=true aspire start --apphost Wafish.AppHost/Wafish.AppHost.csproj --non-interactive
aspire wait github-gateway --apphost Wafish.AppHost/Wafish.AppHost.csproj --non-interactive
```

Aspire forwards GITHUB_CLIENT_ID and GITHUB_CLIENT_SECRET only to the visitor gateway.
Do not commit credentials or put them in static website files. No .env loader is included.
Standalone gateways can receive these variables through their deployment secret configuration.
The plugin does not require Aspire or Keycloak in production.

Open https://localhost:7443/ and follow the protected-page link. Sign in with GitHub, then sign out.
This profile starts Redis, the visitor website, the gateway, and a support API without Keycloak.
The gateway issues application JWTs after GitHub login. The support-ticket button exercises the protected API.
A development-only RSA signing key is created in the topology data directory. No extra credential is required.
Production hosts must provide their own signing key through secret configuration.
Do not enable EnableExternalLogin simultaneously; both profiles use the same local callback port.
Trust the development certificate. If you change ExternalLogin:GatewayPort, update the OAuth application's URLs.

## Local OIDC profile

```bash
EnableExternalLogin=true aspire start --apphost Wafish.AppHost/Wafish.AppHost.csproj --non-interactive
aspire wait visitor-gateway --apphost Wafish.AppHost/Wafish.AppHost.csproj --non-interactive
```

Use the `Visitor login sample` endpoint from Aspire. The gateway uses a fixed direct endpoint, including isolated runs.
The AppHost supplies the actual callback origin to Keycloak and Wafish.
Trust the ASP.NET Core development certificate through normal platform tools. Certificate validation remains enabled.

Open the public page, then its protected support page. Keycloak offers two development accounts:

| User | Permission |
| --- | --- |
| `writer` | Protected pages and support-ticket creation |
| `reader` | Protected pages only |

Passwords are generated secret parameters. Obtain them through Aspire's local secret configuration.
No working credentials are stored in the realm file.
The support API validates the `support-api` audience and `support:write` scope.
The sample returns a ticket identifier without storing or sending a real support request.

Run the browser checks after readiness:

```bash
WAFISH_VISITOR_ORIGIN=https://localhost:7443 WAFISH_TOPOLOGY_ID=default node --use-system-ca scripts/check-external-login.mjs
```

Use the actual gateway origin. The script reads only the sample credentials from the AppHost's user-secrets file.
Override `WAFISH_APPHOST_SECRETS_FILE` when that file uses a different location.
Install the React UI's npm dependencies and Playwright Chromium before running the script.
Set `WAFISH_VISITOR_VERIFY_REFRESH=true` to test real token refresh. This adds a 65-second expiry-window wait.

`ExternalLogin:GatewayPort` and `ExternalLogin:IdentityPort` default to 7443 and 7444.
Use distinct identity ports for simultaneous topologies. The existing default profile remains container-free.
Keycloak's development realm is disposable. Redis sessions do not require persistence across development restarts.

See the [plugin guide](../../src/Wafish.Plugin.ExternalLogin/README.md) for production configuration and limits.

Set `EnableSecondVisitorGateway=true` to add a second gateway on port 7445.
Both replicas share sessions and use the primary public origin.
Set `WAFISH_VISITOR_REPLICA_ORIGIN=https://localhost:7445` for the browser script to verify the second replica.
The script preserves the canonical Host header when accessing that replica.
Production replicas need an ingress preserving the same public origin.

## Logout controls

The protected page provides current-session and all-device sign-out actions.
All-device sign-out affects the current website/provider identity only.
An additional provider button appears when that provider enables OIDC provider logout.
The default sample leaves provider logout opt-in. GitHub sign-out remains local to Wafish.
Use the plugin guide's callback URLs when enabling OIDC provider or backchannel logout.

See [Wafish API tokens](../../docs/visitor-api-tokens.md) for application policies, durable accounts, and key rotation.
