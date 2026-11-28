# Visitor account linking

Set `EnableAccountLinking: true` on the existing `Gateway:ExternalLogin:Sites` profile.
The default is false. This setting belongs to startup configuration, including sites with live provider management.
Register SQLite storage, or implement both `IVisitorAccountRepository` and `IVisitorAccountLinkRepository`.
Managed gateways use the controller's authenticated account service.

Visitors manage login methods at `/_wafish/auth/account` on their configured public origin.
The page lists only their account's identities. It never displays provider tokens or credentials.

## Link and unlink

1. Sign in through a configured provider.
2. Open the account page within five minutes of authentication.
3. Select consent and choose another provider.
4. Complete that provider's login. Keep the original browser session.
5. Sign in again after the change. All account sessions are revoked.

Linking requires matching Origin, CSRF proof, explicit consent, recent authentication, and a verified second identity.
Protected linking state binds the original account, session, provider, and account revision.
Only one pending link exists per initiating session. It expires after five minutes and permits one callback.
OIDC requests fresh authentication with `prompt=login`, `max_age=0`, and a GET callback, except Google below.
GitHub verifies a fresh authorization code with PKCE; GitHub can reuse its existing provider session.

Unlinking uses the same consent, Origin, CSRF, freshness, and revision checks.
The final login method cannot be removed. Conflicting identities return 409; accounts are never merged automatically.
Email addresses and display names do not determine identity ownership.
Each account supports at most 16 identities and 128 active sessions.

Account IDs remain stable after linking or unlinking. Wafish-issued API tokens keep the same account subject.
Permissions come from the current login and application policies. Linking never combines provider roles or grants.
Previously issued API tokens remain valid until expiry, for at most five minutes.
An unlinked identity creates a separate account if it signs in again.

## Persistence and recovery

SQL stores unique website/provider/issuer/subject ownership, account revisions, and bounded operation receipts.
Compare-and-swap revisions prevent concurrent changes from overwriting each other.
Redis blocks account sessions before mutation. A persistent encrypted pending operation prevents uncertain changes from reopening sessions.
A later verified login replays that exact operation. SQL receipts prevent duplicate mutations, then Redis clears the block.
Receipts retain the latest 32 operations per account. Older retries cannot pass the current revision check.

Infrastructure failures return 503. Existing unrelated sessions continue during controller outages.
Account pages and account changes require repository access. Pending changes remain blocked until recovery succeeds.
There is no distributed transaction or automatic timeout that clears an uncertain operation.

All replicas must share account storage, Redis, and Data Protection keys.
Managed deployments use the controller's account storage and website enrollment scope.
Upgrade every replica before enabling this feature. See [Redis Cluster setup and migration](visitor-redis-cluster.md).
When restoring older Redis data against newer account storage, clear visitor sessions before serving traffic.

## Verification

Run `--group visitor-accounts` in the executable regression runner.
Set `WAFISH_EXTERNALLOGIN_REDIS` to an isolated Redis instance for session and callback checks.
Set `WAFISH_ACCOUNT_BROWSER=1` for Chromium consent, secure-cookie, HTTPS redirect, and accessibility checks.
The browser fixture requires Node.js 24, OpenSSL, and installed React test dependencies and Chromium.
It owns its HTTPS proxy, blocks external hosts, and uses local provider fixtures.
Real provider certification remains separate.

Source: [account endpoints](../src/Wafish.Plugin.ExternalLogin/ExternalLoginRuntime.Accounts.cs),
[callback proof](../src/Wafish.Plugin.ExternalLogin/VisitorAccountLinking.cs),
[recovery](../src/Wafish.Plugin.ExternalLogin/VisitorAccountCoordinator.cs),
[SQL ownership](../src/Wafish.Storage.Sqlite/SqliteVisitorAccountLinkRepository.cs).

## Google compatibility

Credentialed Google linking is deferred at the user's request.
The current application omits `auth_time`, including after fresh two-factor authentication.
The strict check remains enforced. Ordinary Google login remains available.
See [the recorded options and resumption criteria](google-login-plan.md#deferred-google-linking-decision).

Google must supply the authentication-time claim before strict account changes can work.
In Google Auth Platform, the app must be **In production** and **Verified**.
Enable **Settings → Advanced Settings → Session age claims**.
See [Google Security Bundle setup](https://developers.google.com/identity/siwg/security-bundle#setup).
A fresh sign-in does not supply this claim while the Google-side setting is unavailable or disabled.

Google linking requests `prompt=select_account` and an essential signed `auth_time` claim.
It does not send unsupported `prompt=login` or assume `max_age` is enforced.
See [Google's protocol reference](https://developers.google.com/identity/openid-connect/reference).

Google must return exactly one valid authentication timestamp within the last five minutes.
Missing, malformed, duplicate, future, or old timestamps cannot authorize account changes.
The original Google session and a new Google link callback both require this proof.
Account selection and renewed consent do not prove recent authentication.
Use a private browser window for fresh authentication when the Google session is too old.
Sign in with the first provider, then link Google before creating a separate Google account in Wafish.

Ordinary login and API access remain available when authentication freshness is missing or old.
Existing Google sessions without the signed claim cannot change login methods.
Other providers retain their existing behavior. Email addresses never link accounts automatically.
Credentialed Google linking acceptance remains deferred; protocol fixtures verify the enforced contract.
Duplicate links show an explicit explanation and a return link. Separate accounts are not merged by linking.
