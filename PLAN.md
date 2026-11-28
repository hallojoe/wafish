# Wafish remaining work

Updated: 2026-11-28. Reviewed against the current checkout.

This backlog contains unresolved work only. Each item identifies current behavior, remaining scope, acceptance criteria, and source entry points.
The [approved implementation specification](docs/visitor-login-implementation.md) records GitHub login and priorities 1–7.
Direct GitHub login and all seven approved priorities are implemented, verified, and merged into `main`.
This includes principal transformation, advanced aggregation, session logout, managed deployment, API tokens, live provider management, and account linking.
Direct Google login is implemented. Remaining credentialed browser acceptance is deferred at the user's request.
The user will publish the release through GitHub. Google linking and Microsoft setup remain deferred.
Redis Cluster implementation and offline migration are verified.
Source files establish implementation status. Branch names and previous discussions do not establish completion.

Complete each task only after implementation and acceptance checks pass.
Record compatibility impact and verification with the change. Retain task IDs when priorities change.
Publishing the user's GitHub release triggers artifact verification and package publication.

<a id="r56"></a>

## R56: Reconcile the release version and package publication

Status: RELEASE HANDOFF; version `1.2.0-rc.1` selected. The user owns publication through the GitHub release UI.

Current: Workflows derive versions from release tags or manual inputs. Local builds default to `0.0.0-dev`.
Package verification covers 24 package projects. NuGet.org currently contains version `1.1.0` for 19 packages.
RouteAuthorization, Redirect, ExternalLogin, ClaimsTransform, and Aggregation are not published there.
GitHub Packages inspection returned 403 because the current token lacks `read:packages`.
Release `v1.1.0` exists without attached release assets. Preserve this published version.

Remaining: After merging PR #76, the user publishes `v1.2.0-rc.1` from the intended `main` commit.
Mark the release as a prerelease. No separate agent publication task is required.
The release workflow verifies artifacts, publishes all 24 packages, and checks downloaded payloads from both feeds.
It retains packages, symbols, manifests, and verification reports as workflow artifacts. It does not attach release assets.
ExternalLogin now has its missing individual publication workflow. Preserve published versions and release history.

Acceptance: The exact release artifacts pass isolated consumer and supported-platform checks.
Published packages match the selected source and version. Record the released compatibility baseline after publication.

Source entry points:

- [Publication workflow](.github/workflows/publish-packages.yml) — release and manual triggers.
- [Publication preparation](scripts/prepare-publication.py) — version validation, package selection, and artifact manifests.
- [Package verification](scripts/verify-packages.py) — API checks and isolated consumers.
- [Published payload verification](scripts/verify-publication.py) — compare both feeds with staged artifacts.
- [Package metadata](src/Directory.Build.props) — local version defaults and package properties.


## EL01-EXT: Certify external visitor login with production providers

Status: Real Google and GitHub login observed. Remaining credentialed browser acceptance is DEFERRED at the user's request.
Google account linking and Microsoft setup also remain DEFERRED.
These deferred checks do not block PR #76. They are not recorded as passed.
The previous GitHub and priority 1–7 implementation is complete.
See [Google login implementation plan](docs/google-login-plan.md) for the callback, credentials, delivery, and acceptance gates.

Current: Site profiles select OIDC, including Google, or direct GitHub providers. Route bindings enforce visitor cookies, provider tokens, or Wafish-issued API tokens.
Explicit live-provider management supports drafts, deployment groups, leased callbacks, and session invalidation.
Optional account linking supports verified ownership, explicit consent, stable account IDs, and account-wide session revocation.
See [account endpoints](src/Wafish.Plugin.ExternalLogin/ExternalLoginRuntime.Accounts.cs) and [durable recovery](src/Wafish.Plugin.ExternalLogin/VisitorAccountCoordinator.cs).
See [provider management](src/Wafish.Plugin.ExternalLogin/VisitorProviderManager.cs) and [administration](src/Wafish.Administration/Management/VisitorProviderAdministration.cs).
Redis shares encrypted sessions and refresh ownership. The optional Aspire profile verifies Keycloak and two gateway replicas.

Remaining validation:

| Validation | Remaining work | Source entry point |
| --- | --- | --- |
| Google browser acceptance — deferred | Real login, protected pages, and support API access were observed. Resume cancellation and both Wafish logout checks when requested. | [Google plan](docs/google-login-plan.md), [OIDC registration](src/Wafish.Plugin.ExternalLogin/ExternalLoginExtensions.cs) |
| Google account linking — deferred | Live Google tokens omitted `auth_time`, including after fresh two-factor authentication. Retain strict checks. Revisit verified-app setup or an explicit authorization-response policy. | [Deferred decision](docs/google-login-plan.md#deferred-google-linking-decision), [link proof](src/Wafish.Plugin.ExternalLogin/VisitorAccountLinking.cs) |
| Microsoft certification — deferred | Wait with tenant and application setup. No Microsoft credentials are required for the Google work. | [OIDC registration](src/Wafish.Plugin.ExternalLogin/ExternalLoginExtensions.cs) |
| GitHub browser acceptance — deferred | Real login, protected pages, and both local logout actions were observed. Resume cancellation acceptance when requested. | [GitHub adapter](src/Wafish.Plugin.ExternalLogin/GitHubLoginAdapter.cs), [sample setup](samples/SampleExternalLogin/README.md) |

Acceptance: Record successful login, denied consent, callback rejection, logout, and applicable API-token behavior for each provider.
Verify refresh where supported. Preserve administration isolation and existing route authorization.
Certificate issuance remains infrastructure-owned. Shared parent-domain cookies and browser token export are outside the current contract.
