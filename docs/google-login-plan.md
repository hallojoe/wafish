# Direct Google login implementation plan

Requested: 2026-11-28. Status: IMPLEMENTED; remaining credentialed Google browser acceptance is DEFERRED at the user's request.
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

Google linking requests `prompt=select_account` and an essential signed `auth_time` claim.
Google requires a published, verified app with Session age claims enabled.
See [Google Security Bundle setup](https://developers.google.com/identity/siwg/security-bundle#setup).
Live testing confirmed this application currently omits `auth_time`, including after fresh two-factor authentication.
It requires actual authentication within five minutes for the initiating session and the linked Google identity.
Missing, malformed, duplicate, future, or old timestamps cannot authorize account changes.
Account selection alone does not renew authentication. Ordinary login and API access remain available.
See [the enforced contract](visitor-account-linking.md#google-compatibility) and
[Google's protocol reference](https://developers.google.com/identity/openid-connect/reference).

Original-session binding, CSRF, consent, replay prevention, uniqueness, and account revision checks remain enforced.
The direct sample enables linking only with `EnableVisitorAccountLinking=true`.
Automated signed-token fixtures verify the contract. Real Google linking acceptance is deferred at the user's request.
See the [deferred decision](#deferred-google-linking-decision) below.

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
- Reject missing or stale Google authentication without bypassing consent or original-session requirements.

Run scoped executable regression checks, affected full suites, package compatibility, and the Release solution build.
Maintain at least 80% coverage for changed executable code. Run browser and UI checks when their behavior changes.
Verify an Aspire-managed topology using isolated test resources and trusted HTTPS.
Use local provider fixtures in automated runs. Keep credentialed Google consent interactive in the user's normal browser.

Live acceptance records login, cancellation, logout, protected API access, and the exact configured callback.
Confirm the running gateway generates the registered redirect before opening Google consent.
Update the sample README, plugin README, and root README with verified behavior and commands.
Close the relevant [GitHub issue](https://github.com/hallojoe/wafish/issues/78) only after acceptance passes.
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

[Google regression checks](../tests/Wafish.Regression/GoogleLoginChecks.cs) cover discovery, callbacks, application tokens, logout, verified linking, and freshness rejection.
[Direct-profile checks](../scripts/check-direct-login.py) verify Aspire readiness, profile isolation, restart, signing keys, and conflicting flags.
Google linking enforces signed recent authentication in account actions and callbacks.
Follow the [sample startup instructions](../samples/SampleExternalLogin/README.md#direct-google-profile) for interactive acceptance.
Credentialed Google login, protected pages, and support ticket creation were observed.
Cancellation and both Google browser logout checks are deferred at the user's request.
These checks do not block PR #76. Their deferral does not establish successful acceptance.
Microsoft setup remains deferred.

## Deferred Google linking decision

Decision: **DEFERRED**, 2026-11-28, at the user's request. Keep ordinary Google login available.
Retain the strict authentication-time requirement. Do not add an automatic fallback or change Google application settings.

Observed blocker: Google returned no `auth_time` at token validation or ticket creation.
The user completed fresh two-factor authentication in a private window. The claim was still absent.
The earlier message combined missing proof with old authentication. It did not establish that authentication was old.
Repeated private-window sign-ins cannot resolve an unavailable claim.

Options to reconsider:

| Option | Required work | Assurance and limitation |
| --- | --- | --- |
| Keep strict authentication time | Publish and verify the Google application. Enable Session age claims. Repeat credentialed acceptance. | Requires signed Google authentication within five minutes. Missing or old proof remains rejected. |
| Explicit authorization-response policy | Design an opt-in provider setting, configuration validation, documentation, and regression tests. | Proves a fresh validated authorization response. Google can reuse an existing session; recent password or MFA entry is unproven. |

The second option follows the existing GitHub authorization-response approach. It is proposed, not implemented or approved.
Neither option permits email-based account merging or bypasses consent, original-session binding, replay prevention, or ownership checks.

Google documents the strict option's prerequisites in [Security Bundle setup](https://developers.google.com/identity/siwg/security-bundle#setup).
Google does not support requests that force Google Account reauthentication.

Resume only after selecting an assurance policy and meeting its prerequisites.
Then test both linking directions, missing and old proof, cancellation, replay, ownership conflicts, and account-session revocation.
Verify static and live provider configurations. Record real-provider results separately from fixture results.

Source entry points:

- [OIDC requests and callbacks](../src/Wafish.Plugin.ExternalLogin/ExternalLoginExtensions.cs).
- [Authentication proof and link completion](../src/Wafish.Plugin.ExternalLogin/VisitorAccountLinking.cs).
- [Account actions](../src/Wafish.Plugin.ExternalLogin/ExternalLoginRuntime.Accounts.cs).
- [Provider profiles](../src/Wafish.Plugin.ExternalLogin/VisitorProviderProfiles.cs).
- [Google regression checks](../tests/Wafish.Regression/GoogleLoginChecks.cs).

## Deferred scope

Microsoft setup remains deferred at the user's request.
Google account-linking compatibility and its alternative assurance policy are deferred as described above.
Google API access, offline refresh grants, Workspace-only access rules, and Google account logout are separate enhancements.
Shared parent-domain cookies, browser token export, and automatic account merging remain excluded.
