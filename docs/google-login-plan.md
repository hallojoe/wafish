# Direct Google login implementation plan

Requested: 2026-11-28. Status: IMPLEMENTED; credentialed Google browser acceptance remains pending.
Microsoft setup remains deferred. Existing GitHub login must continue to work.

## Callback and credentials

Create a Google OAuth client with application type **Web application**.
Register this exact authorized redirect URI, without a trailing slash:

```text
https://localhost:7443/_wafish/auth/callback/website/google
```

The website origin is `https://localhost:7443`. This server flow does not require a JavaScript login SDK.
The callback follows the existing `website` site ID and `google` provider ID.
Production uses `https://<public-host>/_wafish/auth/callback/website/google`, registered separately with Google.
Google requires an exact redirect match, including scheme, path, and trailing slash.
See [Google's OIDC guide](https://developers.google.com/identity/openid-connect/openid-connect).

Credentials can be stored now, from the repository root:

```bash
dotnet user-secrets set "Parameters:google-client-id" "<client-id>" --project Wafish.AppHost
dotnet user-secrets set "Parameters:google-client-secret" "<client-secret>" --project Wafish.AppHost
```

The AppHost consumes these parameter names.
It forwards `GOOGLE_CLIENT_ID` and `GOOGLE_CLIENT_SECRET` only to the visitor gateway.
Do not include credential values in configuration files, browser code, logs, screenshots, or test reports.
Configure Google's consent audience and any required test-user access before live validation.

Source: [callback naming](../src/Wafish.Plugin.ExternalLogin/ExternalLoginOptions.cs),
[existing credential forwarding](../Wafish.AppHost/DirectLoginResources.cs).

## 1. Reuse ExternalLogin and OIDC

Keep the existing ExternalLogin plugin and ASP.NET Core OIDC handler. A separate Google plugin is unnecessary.
Use this provider profile within the existing website configuration:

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

Keep authorization code flow, PKCE S256, state, nonce, secure cookies, Redis sessions, and local return-path validation.
Resolve endpoints and signing keys through discovery. Retain strict signature, issuer, audience, expiry, and nonce validation.
Google advertises S256 and the selected scopes in its [discovery document](https://accounts.google.com/.well-known/openid-configuration).

Identify accounts by validated issuer and `sub`, scoped to the website and provider.
Treat names and email as display claims. Do not authorize users or link accounts by matching email.
Test missing optional profile claims. Keep the advertised HTTPS issuer as the default accepted issuer.
Do not add legacy issuer aliases or change account identity normalization without explicit tests and migration analysis.

Do not request Google API permissions or offline access for this login-only flow.
Do not forward Google access tokens to the support API or browser.
Local sessions retain their configured idle and absolute lifetimes.
A provider access token expiring must not break an otherwise valid local session using Wafish-issued API tokens.

Source: [OIDC events](../src/Wafish.Plugin.ExternalLogin/ExternalLoginExtensions.cs),
[identity extraction](../src/Wafish.Plugin.ExternalLogin/VisitorSessionIdentity.cs),
[account assignment and API tokens](../src/Wafish.Plugin.ExternalLogin/VisitorApiTokens.cs).

## 2. Add an Aspire sample profile

Add `EnableGoogleLogin=true` and the two secret parameters above.
Support Google alone, without requiring GitHub credentials or starting Keycloak.
Start one visitor gateway, static website, support API, and Aspire-managed Redis instance.
Retain port 7443 and the callback shown above. Reject conflicting profiles before starting resources.

Also support Google and GitHub together on one website and gateway.
The login selector must show both providers; explicit `/login/google` and `/login/github` links must work.
Do not start two gateways claiming port 7443 when both flags are enabled.
Keep the Keycloak profile separate from these direct-provider profiles.

Extract shared sample wiring only where needed. Preserve the existing GitHub profile's resource names and persistent paths.
Combined mode must retain GitHub's account database, Redis namespace, and Data Protection keys.
Google-only mode may use separate documented sample state. Do not silently migrate accounts between sample profiles.
Configured production providers continue to share their website's existing account repository.

For this Linux workstation, document `ASPIRE_CONTAINER_RUNTIME=podman` and the verified `SSL_CERT_DIR` setting.
Use Aspire start, wait, describe, and exact-AppHost stop commands.
Keep TLS verification enabled. Include a single copy-paste run block after implementation passes readiness checks.

Source: [AppHost selection](../Wafish.AppHost/AppHost.cs),
[GitHub topology](../Wafish.AppHost/DirectLoginResources.cs),
[sample host](../samples/SampleExternalLogin/Program.cs),
[local sample instructions](../samples/SampleExternalLogin/README.md).

## 3. Verify protected pages, API access, and logout

Public pages remain anonymous. `/logged-in/*` requires the visitor session.
The support API continues to accept Wafish-issued JWTs with the configured audience and application scope.
Use the existing sample application policy. Google scopes must not become application permissions.
Verify that logged-out visitors cannot create a support ticket.
The sample must return its existing simulated ticket result, without sending a real request.

Single-session and all-device logout end Wafish sessions. They do not claim to sign users out of Google.
Google discovery currently provides no OIDC end-session endpoint; leave remote and backchannel logout disabled.
See [Google discovery](https://accounts.google.com/.well-known/openid-configuration).
Existing application JWTs retain their bounded expiry after logout.

Source: [route enforcement](../src/Wafish.Plugin.ExternalLogin/ExternalLoginRuntime.cs),
[logout](../src/Wafish.Plugin.ExternalLogin/ExternalLoginRuntime.Logout.cs),
[support endpoint and policy](../samples/SampleExternalLogin/Program.cs).

## 4. Account-linking compatibility gate

The current OIDC linking challenge sets `prompt=login` and `max_age=0`.
Google documents `none`, `consent`, and `select_account` prompts; do not assume `prompt=login` works.
Its reference supports requesting `auth_time` through the `claims` parameter.
See [Google's protocol reference](https://developers.google.com/identity/openid-connect/reference).

Before enabling Google linking, verify a supported challenge and the meaning of its returned authentication time.
Account selection and renewed consent alone do not prove that credentials were recently entered.
Define whether fresh provider proof or actual reauthentication is required, and enforce that definition in callback validation.
Retain original-session binding, CSRF, consent, replay prevention, uniqueness, and account revision checks.
Do not weaken existing provider behavior or merge GitHub and Google identities by email.

Keep account linking disabled in the initial Google sample.
If Google is added to an account-linking-enabled site, unsupported linking must be clearly unavailable and rejected safely.
Implement a bounded provider-capability option only if needed; preserve existing profile defaults and live-generation validation.
Google linking acceptance remains separate until the freshness contract is demonstrated with real Google responses.
Basic Google login and Wafish API tokens must not depend on this unresolved capability.

Source: [OIDC linking challenge](../src/Wafish.Plugin.ExternalLogin/ExternalLoginExtensions.cs),
[link proof](../src/Wafish.Plugin.ExternalLogin/VisitorAccountLinking.cs),
[account actions](../src/Wafish.Plugin.ExternalLogin/ExternalLoginRuntime.Accounts.cs),
[live generations](../src/Wafish.Plugin.ExternalLogin/VisitorProviderManager.cs).

## 5. Acceptance and delivery

Deliver one feature branch and PR for direct Google login, sample wiring, regression checks, and setup documentation.
Do not mark live validation complete from fixture tests alone.

Automated checks:

- Validate provider settings and missing credential references without logging values.
- Verify the exact callback, discovery, PKCE, nonce, and requested scope set.
- Reject invalid signatures, issuer, audience, expiry, missing subject, nonce, state, correlation, and callback replay.
- Handle denied consent and provider failures without issuing a session.
- Verify private-page access, public-page access, CSRF, API audience/scope enforcement, and local logout.
- Verify ordinary login works without refresh tokens and without Google API permissions.
- Verify Google-only and combined profiles; preserve existing GitHub and Keycloak regression behavior.
- Exercise both static provider configuration and existing live-provider validation paths.
- Reject unsupported linking without bypassing consent or recent-authentication requirements.

Run scoped executable regression checks, affected full suites, package compatibility, and the Release solution build.
Maintain at least 80% coverage for changed executable code. Run browser and UI checks when their behavior changes.
Verify an Aspire-managed topology using isolated test resources and trusted HTTPS.
Use local provider fixtures in automated runs. Keep credentialed Google consent interactive in the user's normal browser.

Live acceptance records login, cancellation, logout, protected API access, and the exact configured callback.
Confirm the running gateway generates the registered redirect before opening Google consent.
Update the sample README, plugin README, and root README with verified behavior and commands.
Remove completed Google login work from PLAN.md only after acceptance passes.
Retain Google linking follow-up work there if its separate gate remains unresolved.

Source: [OIDC regression checks](../tests/Wafish.Regression/ExternalLoginChecks.cs),
[API token checks](../tests/Wafish.Regression/VisitorTokenChecks.cs),
[provider checks](../tests/Wafish.Regression/VisitorProviderChecks.cs),
[account checks](../tests/Wafish.Regression/VisitorAccountChecks.Browser.cs).

## Implementation status

Direct Google and combined Google/GitHub Aspire profiles are implemented in [DirectLoginResources](../Wafish.AppHost/DirectLoginResources.cs).
Google-only mode requires only Google credentials. Combined mode retains GitHub state and resource names.
The existing OIDC handler supplies login. A missing provider session ID is omitted from stored ticket properties.
This prevents an empty serialized value from breaking all-device logout.
The sample refreshes persisted backend destinations before activation when Aspire assigns new backend ports.
Account records and signing keys remain intact during a GitHub-to-combined restart.

[Google regression checks](../tests/Wafish.Regression/GoogleLoginChecks.cs) cover discovery, callbacks, application tokens, logout, and linking rejection.
[Direct-profile checks](../scripts/check-direct-login.py) verify Aspire readiness, profile isolation, restart, signing keys, and conflicting flags.
Google linking remains blocked in account actions, challenges, and callbacks.
Follow the [sample startup instructions](../samples/SampleExternalLogin/README.md#direct-google-profile) for interactive acceptance.
Credentialed Google consent, cancellation, and browser logout remain pending. Microsoft setup remains deferred.

## Deferred scope

Microsoft setup remains deferred at the user's request.
Google API access, offline refresh grants, Workspace-only access rules, and Google account logout are separate enhancements.
Shared parent-domain cookies, browser token export, and automatic account merging remain excluded.
