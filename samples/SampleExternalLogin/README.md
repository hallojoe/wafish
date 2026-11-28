# External login sample

This project runs three roles: a static website, a gateway, and a support API.
Direct Google and GitHub profiles use Aspire-managed Redis. The local OIDC profile also starts Keycloak.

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

## Direct Google profile

Create a Google OAuth client with application type **Web application**.
Add this exact authorized redirect URI:

```text
https://localhost:7443/_wafish/auth/callback/website/google
```

No authorized JavaScript origin is required for this server login flow.
Configure the consent audience and test users in Google Cloud.
Store credentials in AppHost user secrets:

```bash
dotnet user-secrets set "Parameters:google-client-id" "<client-id>" --project Wafish.AppHost
dotnet user-secrets set "Parameters:google-client-secret" "<client-secret>" --project Wafish.AppHost
```

Run this block from the repository root after storing credentials.
It uses rootless Podman and the Linux development certificate trust directory.
Port 7443 must be available. Stop an existing login sample through its exact AppHost first.

```bash
(
  set -e
  export ASPIRE_CONTAINER_RUNTIME=podman
  export SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:/etc/ssl/certs${SSL_CERT_DIR:+:$SSL_CERT_DIR}"
  export EnableGoogleLogin=true EnableGitHubLogin=false EnableExternalLogin=false
  apphost="$PWD/Wafish.AppHost/Wafish.AppHost.csproj"
  aspire start --apphost "$apphost" --isolated --non-interactive
  aspire wait google-gateway --apphost "$apphost" --timeout 60 --non-interactive
  aspire describe --apphost "$apphost"
  xdg-open "https://localhost:7443/logged-in/"
)
```

Use Docker instead when its daemon is available. Keep HTTPS certificate validation enabled.
Aspire forwards `GOOGLE_CLIENT_ID` and `GOOGLE_CLIENT_SECRET` only to the visitor gateway.
Google-only mode does not require GitHub credentials or Keycloak.
It starts `google-gateway`, `google-static`, `google-support`, and `google-sessions` alongside the ordinary sample resources.

Verify Google consent, protected pages, ticket creation, cancellation, and both local sign-out actions in your browser.
Automated fixtures verify protocol handling. They do not establish successful consent for your Google application.
Login requests `openid`, `profile`, and `email`. It does not request Google API access or offline grants.
The support API uses Wafish-issued application JWTs. Google tokens never reach the browser or support API.
Sign-out ends Wafish sessions. It does not sign you out of Google.
Google account changes require recent signed authentication proof. See the optional linking profile below.

Stop only this AppHost when finished:

```bash
aspire stop --apphost "$PWD/Wafish.AppHost/Wafish.AppHost.csproj" --non-interactive
```

### Optional account linking

Set `EnableVisitorAccountLinking=true` before starting the direct-provider AppHost.
The default is false. Open `https://localhost:7443/_wafish/auth/account` after signing in.
Google requires actual authentication within five minutes. Account selection alone does not renew this proof.
Strict Google linking also requires Google Security Bundle setup: a published, verified app with Session age claims enabled.
See [Google setup requirements](../../docs/visitor-account-linking.md#google-compatibility).
Google linking acceptance is deferred. Current credentials permit ordinary login but do not return the required `auth_time` claim.
See [the deferred decision](../../docs/google-login-plan.md#deferred-google-linking-decision) before repeating linking checks.
Use a private window for fresh sign-in after enabling the required claim.

For a clean acceptance test, use a new `TopologyId` and sign in with GitHub first.
Link Google from the account page before signing in separately with Google.
Existing separate accounts cannot be merged automatically, even when email addresses match.
See [account linking](../../docs/visitor-account-linking.md#google-compatibility) for freshness and recovery requirements.

### Google and GitHub together

Store both credential pairs. Set both `EnableGoogleLogin=true` and `EnableGitHubLogin=true` in the run block.
Change the readiness resource to `github-gateway`.
Both providers share one website, gateway, and callback port.
The login selector offers both providers. Explicit entries are `/_wafish/auth/login/google` and `/_wafish/auth/login/github`.

GitHub-only and combined modes retain the `github-*` resource names, database, session namespace, keys, and signing key.
Google-only mode uses separate `google-*` state under the same topology directory.
The sample refreshes stored backend addresses before activation because Aspire can change backend ports after restart.
Account records and token-origin validation remain intact.
Switching profiles does not migrate accounts or sessions. Matching email addresses never merge accounts.
Keep the same gateway port when switching direct-provider profiles. Use a new `TopologyId` when changing the public origin.
`EnableExternalLogin=true` conflicts with either direct-provider flag.
If you change `ExternalLogin:GatewayPort`, register the matching callback port with each provider.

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
The default sample leaves provider logout opt-in. GitHub and Google sign-out remain local to Wafish.
Use the plugin guide's callback URLs when enabling OIDC provider or backchannel logout.

See [Wafish API tokens](../../docs/visitor-api-tokens.md) for application policies, durable accounts, and key rotation.
