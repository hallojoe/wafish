# External login

`external-login` protects routes with OIDC or direct GitHub visitor sessions. It supports static pages and same-origin API calls.
Provider settings load at startup. Route bindings reload through normal Wafish configuration activation.
Changing a site profile invalidates its existing sessions and pending login callbacks.
Visitor authentication is separate from administration authentication.

## Host registration

```csharp
builder.Services.AddWafishStorage().AddWafishRuntime();
builder.Services.AddWafishExternalLogin(builder.Configuration, builder.Environment);
var app = builder.Build();
app.UseWafishGateway();
```

The package namespace is `Wafish.Plugin.ExternalLogin`.
Configure trusted forwarded headers before the gateway when an ingress changes the public origin.
The plugin never trusts arbitrary forwarded headers automatically. HTTPS and certificate validation remain required.
Path-base hosting is not supported. Public origins must use the root path.
Keep static and API origins private. Allow backend traffic only from the gateway or another authenticated caller.

```json
{
  "Gateway": {
    "ExternalLogin": {
      "RedisConnectionReference": "Secrets:VisitorRedis",
      "Namespace": "my-visitor-deployment",
      "KeyRingPath": "/run/wafish/visitor-keys",
      "KeyCertificatePath": "/run/secrets/visitor-key-encryption.pfx",
      "KeyCertificatePasswordReference": "Secrets:KeyPassword",
      "Sites": [{
        "Id": "website",
        "Origin": "https://example.com",
        "IdleMinutes": 30,
        "AbsoluteMinutes": 480,
        "Providers": [{
          "Id": "identity",
          "DisplayName": "Sign in",
          "Authority": "https://identity.example.com/realms/website",
          "ClientId": "wafish",
          "ClientSecretReference": "Secrets:VisitorClient",
          "Scopes": ["openid", "profile", "support:write"]
        }],
        "ApiTargets": [{
          "Id": "support",
          "Origins": ["https://support.internal"],
          "Audience": "support-api",
          "RequiredScopes": ["support:write"]
        }]
      }]
    }
  }
}
```

Supply referenced secrets through your host's secret configuration provider.
All replicas require the same namespace, shared key directory, and key encryption certificate.
Production requires key encryption. Development may omit the encryption certificate.
Keep the key directory separate from Redis. Restrict both to the gateway's identity.

Register this exact callback with the provider:

```text
https://example.com/_wafish/auth/callback/website/identity
```

Authorities must support OIDC authorization code flow, PKCE, and client-secret authentication.
Refresh requests use `client_secret_post`. Providers requiring other token authentication methods need an adapter.
Request the provider's refresh-token scope or grant when required.

## Direct Google login

Google uses the existing OIDC provider and visitor session implementation. Keycloak is not required.
Add this provider to the website's `Providers` array:

```json
{
  "Id": "google",
  "Type": "Oidc",
  "DisplayName": "Google",
  "Authority": "https://accounts.google.com",
  "ClientIdReference": "GOOGLE_CLIENT_ID",
  "ClientSecretReference": "GOOGLE_CLIENT_SECRET",
  "Scopes": ["openid", "profile", "email"],
  "EnableProviderLogout": false,
  "EnableBackchannelLogout": false
}
```

Register `https://<public-host>/_wafish/auth/callback/website/google` as an authorized redirect URI for a Web application client.
Supply credential references through deployment secrets. The callback must match the site's public origin exactly.
See the [local sample](../../samples/SampleExternalLogin/README.md#direct-google-profile) for Aspire secrets and commands.

Discovery supplies endpoints and signing keys. Login uses authorization code flow, PKCE, state, nonce, and strict token validation.
Validated issuer and subject identify the account. Names and email are optional display claims.
The login profile requests no offline grant or Google API permissions.
Use `WafishIssued` API targets for application APIs. Provider access-token expiry does not end the local visitor session.
See [application tokens](../../docs/visitor-api-tokens.md) for audience, scope, and application policy configuration.

Keep Google provider and backchannel logout disabled. Local logout does not end the Google session.
Google publishes no end-session endpoint in its [discovery document](https://accounts.google.com/.well-known/openid-configuration).
Google account linking requires a signed `auth_time` within five minutes. Account selection alone is insufficient.
See [Google linking requirements](../../docs/visitor-account-linking.md#google-compatibility).
Credentialed Google linking is deferred because the current application omits `auth_time`.
See [the deferred options](../../docs/google-login-plan.md#deferred-google-linking-decision). Ordinary login does not require recent Google authentication.

## Direct GitHub login

GitHub uses the same plugin and visitor sessions. Keycloak is not required.
Replace an OIDC provider entry with:

```json
{
  "Id": "github",
  "Type": "GitHub",
  "DisplayName": "GitHub",
  "ClientIdReference": "GITHUB_CLIENT_ID",
  "ClientSecretReference": "GITHUB_CLIENT_SECRET"
}
```

Set the referenced values in the gateway's environment or secret configuration.
Do not add Authority or Scopes. The adapter uses public GitHub endpoints and requests no additional permissions.
ClientIdReference also works for OIDC. Specify either ClientId or ClientIdReference, never both.
Existing providers without Type remain OIDC providers.

Register `https://example.com/_wafish/auth/callback/website/github` in the GitHub OAuth application.
Start login through `/_wafish/auth/login/github?returnUrl=/logged-in/`.
The adapter validates state and PKCE, then identifies users through GitHub's numeric account ID.
Names and email addresses do not establish identity. Tokens are discarded after identity verification.
GitHub sessions can protect pages and API routes without ApiTarget. They cannot forward a provider token to application APIs.
Session logout does not end the user's GitHub session. Session expiry requires another login.
See the [sample](../../samples/SampleExternalLogin/README.md#direct-github-profile) for local credentials and URLs.

## Route bindings

Use exact route hosts matching the configured origin's authority, including nondefault ports.
Give protected routes priority over public catch-all routes.

```json
{ "site": "website", "mode": "page" }
```

```json
{ "site": "website", "mode": "api", "apiTarget": "support" }
```

`page` redirects unauthenticated GET/HEAD requests to login. Other requests receive 401.
`api` always returns 401 for missing sessions. It never redirects to login.
Without `apiTarget`, the route enforces a session but forwards no credentials.

Native authorization and `route-authorization` requirements still apply.
Native policies must not select unrelated authentication schemes.
Explicit anonymous policies conflict with this plugin.
Internal aggregation calls enforce the child's site and session requirements without interactive login.
Protected requests bypass the response cache through their original session cookie. Responses use `Cache-Control: no-store`.

The dashboard schema lists configured site and API identifiers. It cannot change providers or expose secrets.

## Browser endpoints

| Endpoint | Behavior |
| --- | --- |
| `GET /_wafish/auth/login` | Provider selector; one provider redirects immediately |
| `GET /_wafish/auth/login/{provider}` | Starts login with a local `returnUrl` |
| `GET /_wafish/auth/session` | Authentication state, display name, and CSRF token |
| `POST /_wafish/auth/logout` | Deletes the current Wafish session |
| `POST /_wafish/auth/logout/all` | Deletes this website's sessions for the current provider identity |
| `POST /_wafish/auth/logout/provider` | Deletes the current session and requests supported OIDC provider logout |
| `POST /_wafish/auth/backchannel/{site}/{provider}` | Accepts an enabled provider's signed logout token |

The prefix is reserved. Authentication endpoint requests have a bounded per-instance rate limit.
Sessions use Secure, HttpOnly, host-only cookies. Access and refresh tokens remain encrypted in Redis.
Different sites cannot share hostnames, including different ports on the same hostname.

Read the CSRF token from the session endpoint. Send it in `X-Wafish-CSRF` for unsafe requests.
The request must also carry an `Origin` matching the configured site.
Use same-origin browser calls. Cross-origin browser API access is not supported by this feature.

```javascript
const session = await fetch('/_wafish/auth/session').then(response => response.json());
await fetch('/api/support/tickets', {
  method: 'POST',
  headers: { 'X-Wafish-CSRF': session.csrfToken }
});
```

## Downstream tokens

Configure the identity provider to issue an access token for the API during login.
`Audience` records the required API contract; it does not change the provider's token audience.
Wafish treats access tokens as opaque. The receiving API must validate issuer, audience, expiry, and permissions.
Required scopes are checked against the provider's granted scopes before forwarding.

Only configured HTTPS destination origins receive bearer tokens. Incoming authorization and cookie headers are stripped.
Gateway session cookies are also removed on public routes. Public backends cannot set gateway session cookies.
Internal child requests never forward the parent browser's credentials to unprotected destinations.
Protected routes discard backend `Set-Cookie` headers. They cannot support applications that require their own cookie sessions.
Do not add host-side custom transforms that replace the final destination after credential enforcement.

Refresh starts within 60 seconds of expiry. Redis serializes refresh across replicas.
An uncertain refresh remains fenced. A request after 30 seconds invalidates an abandoned refresh session.
This prevents reuse of rotated refresh tokens after process failure.
Logout and expired Redis records cannot be restored by late refresh results.

Missing grants return 403. Expired credentials return 401. Infrastructure failures return 503.
Local logout does not revoke an already issued access token or end the identity provider's SSO session.

## Verification and limits

Run the `external-login` regression group. Set `WAFISH_EXTERNALLOGIN_REDIS` to an isolated Redis instance for live checks.
The [Aspire sample](../../samples/SampleExternalLogin/README.md) tests real Keycloak login and API permissions.
Metrics use the `Wafish.ExternalLogin` meter and `wafish.external_login.outcomes` counter. Labels contain outcomes only.

Wafish-issued API tokens, explicit account linking, and opt-in live provider management are supported.
Certificate issuance and renewal remain infrastructure responsibilities.

## Logout across sessions

`POST /_wafish/auth/logout/all` requires the current visitor cookie, matching Origin, and CSRF proof.
It revokes every session matching website, provider, validated issuer, and subject.
Other websites, providers, issuers, and users retain their sessions. A subsequent login can create a new session.
Refresh and cookie renewal cannot recreate deleted sessions.

Redis indices contain opaque handles and identity hashes. Tickets and provider tokens remain encrypted.
Each provider identity and provider-session index permits at most 128 active sessions.
Expired members are pruned during registration. Revocation deletes the bounded set atomically across gateway replicas.
Existing tickets acquire indices when used. Revocation barriers prevent unseen legacy tickets from escaping a logout.
Upgrade every gateway replica before enabling provider callbacks. Mixed old and new runtimes cannot guarantee indexed revocation.
Session indexing uses atomic multi-key Lua scripts in one Redis logical database.
Set `UseRedisCluster=true` for the cluster-compatible key layout. Each namespace occupies one hash slot.
Existing sessions require [offline migration](../../docs/visitor-redis-cluster.md). The default preserves standalone keys.

## OIDC backchannel logout

Enable `EnableBackchannelLogout: true` on the provider profile. Register this URL at the provider:

```text
https://example.com/_wafish/auth/backchannel/website/provider-id
```

The endpoint accepts one URL-encoded `logout_token` field. It does not use browser cookies or CSRF tokens.
Wafish validates the signature, exact discovery issuer, client audience, event, timestamp, and unique token identifier.
Tokens require a subject, provider session ID, or both. A combined subject/session token revokes their intersection.
Nonce-bearing login tokens, duplicate claims, unsupported algorithms, and replayed messages are rejected.
RSA, RSA-PSS, and ECDSA signatures are supported. Configured algorithm restrictions also apply.
Messages must be at most five minutes old and no more than sixty seconds ahead.
Optional expiry is checked. Replay identifiers remain reserved for ten minutes.
Key-discovery failures return 503. Invalid or replayed tokens return 400. Accepted tokens return 200, including unknown sessions.

Revocation and replay registration are atomic. A signed cutoff also rejects late callbacks carrying older identity proof.
Issued access tokens are not revoked by deleting a Wafish session. APIs must enforce their own token expiry and revocation policy.
The implementation follows [OIDC backchannel logout](https://openid.net/specs/openid-connect-backchannel-1_0.html).
GitHub does not use these OIDC endpoints; its logout remains local to Wafish.

## Provider logout

Enable `EnableProviderLogout: true` only for an OIDC provider supporting its discovered `end_session_endpoint`.
Register this post-logout redirect URI:

```text
https://example.com/_wafish/auth/signed-out/website/provider-id
```

`POST /_wafish/auth/logout/provider` removes the local session first.
It then redirects the browser using the provider's logout endpoint and stored ID-token hint.
The callback returns to the fixed website root. Arbitrary return URLs are not accepted.
If discovery fails, provider logout is disabled, or no ID-token hint exists, local logout still returns 204.
The unsigned default `/signout-oidc` endpoint is disabled. Backchannel messages use the dedicated signed endpoint.
See [OIDC RP-initiated logout](https://openid.net/specs/openid-connect-rpinitiated-1_0.html).

The session endpoint exposes `providerLogoutEnabled` for browser controls. It never exposes stored tokens.
For browser navigation, submit a same-origin form containing one hidden `csrfToken` field to the provider logout endpoint.
Origin must still match. The existing `X-Wafish-CSRF` header remains supported for API-style logout requests.
The sample includes separate current-session, all-device, and enabled-provider logout controls.

Run the `visitor-logout`, `external-login`, and `github-login` regression groups with isolated Redis.

## Application API tokens

`WafishIssued` targets use durable website account IDs and gateway-local RS256 signing.
Provider forwarding remains the default. GitHub tokens remain discarded.
See [API token configuration](../../docs/visitor-api-tokens.md) for scopes, JWT validation, replicas, and rotation.

## Live provider management

Startup registration remains the default. Explicit live-provider opt-in enables immutable provider generations.
Management APIs require separate registration and credential-management permission.
See [provider management](../../docs/visitor-provider-management.md) for imports, deployment groups, callbacks, and revisions.

## Visitor account linking

Set `EnableAccountLinking: true` on a site profile to enable `/_wafish/auth/account`.
Changes require recent login, consent, CSRF proof, and verified identity ownership.
See [account linking](../../docs/visitor-account-linking.md) for storage, recovery, and deployment requirements.
