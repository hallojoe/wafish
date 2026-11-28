# Wafish remaining work

Updated: 2026-11-28. Reviewed against the current checkout.

This backlog contains unresolved work only. Each item identifies current behavior, remaining scope, acceptance criteria, and source entry points.
The [approved implementation specification](docs/visitor-login-implementation.md) records GitHub login and priorities 1–7.
Direct GitHub login and all seven approved priorities are implemented, verified, and merged into `main`.
This includes principal transformation, advanced aggregation, session logout, managed deployment, API tokens, live provider management, and account linking.
Direct Google login is implemented. Credentialed browser acceptance remains pending in [the Google login plan](docs/google-login-plan.md).
Release publication and credentialed provider acceptance remain open. Microsoft setup remains deferred.
Redis Cluster implementation and offline migration are verified.
Source files establish implementation status. Branch names and previous discussions do not establish completion.

Complete each task only after implementation and acceptance checks pass.
Record compatibility impact and verification with the change. Retain task IDs when priorities change.
Publication requires a separate release decision and verification of the exact artifacts.

<a id="r56"></a>

## R56: Reconcile the release version and package publication

Status: AUDITED; version `1.2.0-rc.1` selected; final artifact verification and publication remain pending.

Current: Workflows derive versions from release tags or manual inputs. Local builds default to `0.0.0-dev`.
Package verification covers 24 package projects. NuGet.org currently contains version `1.1.0` for 19 packages.
RouteAuthorization, Redirect, ExternalLogin, ClaimsTransform, and Aggregation are not published there.
GitHub Packages inspection returned 403 because the current token lacks `read:packages`.
Release `v1.1.0` exists without attached release assets. Preserve this published version.

Remaining: Complete supported-platform checks for `1.2.0-rc.1` and publish the exact selected source.
Verify both feeds and retain release artifacts. ExternalLogin now has its missing individual publication workflow.
Align metadata and installation examples with the selected release. Preserve published versions and release history.

Acceptance: The exact release artifacts pass isolated consumer and supported-platform checks.
Published packages match the selected source and version. Record the released compatibility baseline after publication.

Source entry points:

- [Publication workflow](.github/workflows/publish-packages.yml) — release and manual triggers.
- [Publication preparation](scripts/prepare-publication.py) — version validation, package selection, and artifact manifests.
- [Package verification](scripts/verify-packages.py) — API checks and isolated consumers.
- [Package metadata](src/Directory.Build.props) — local version defaults and package properties.


## EL01-EXT: Certify external visitor login with production providers

Status: Real Google and GitHub login observed. Complete linking and cancellation acceptance. Microsoft setup remains DEFERRED at the user's request.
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
| Google browser acceptance — pending | Real login, protected pages, and support API access were observed. Complete cancellation and Google logout acceptance. | [Google plan](docs/google-login-plan.md), [OIDC registration](src/Wafish.Plugin.ExternalLogin/ExternalLoginExtensions.cs) |
| Google account-linking acceptance — pending | Signed recent authentication and supported challenges are implemented. Verify actual Google `auth_time` and linking interactively. | [OIDC challenge](src/Wafish.Plugin.ExternalLogin/ExternalLoginExtensions.cs), [link proof](src/Wafish.Plugin.ExternalLogin/VisitorAccountLinking.cs) |
| Microsoft certification — deferred | Wait with tenant and application setup. No Microsoft credentials are required for the Google work. | [OIDC registration](src/Wafish.Plugin.ExternalLogin/ExternalLoginExtensions.cs) |
| GitHub browser acceptance | Real login, protected pages, and both local logout actions were observed. Complete cancellation acceptance. | [GitHub adapter](src/Wafish.Plugin.ExternalLogin/GitHubLoginAdapter.cs), [sample setup](samples/SampleExternalLogin/README.md) |

Acceptance: Record successful login, denied consent, callback rejection, logout, and applicable API-token behavior for each provider.
Verify refresh where supported. Preserve administration isolation and existing route authorization.
Certificate issuance remains infrastructure-owned. Shared parent-domain cookies and browser token export are outside the current contract.
