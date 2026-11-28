# Wafish remaining work

Updated: 2026-11-28. Reviewed against the current checkout.

This backlog contains unresolved work only. Each item identifies current behavior, remaining scope, acceptance criteria, and source entry points.
The [approved implementation specification](docs/visitor-login-implementation.md) records GitHub login and priorities 1–7.
Direct GitHub login, G06-FULL, G01-EXT, session logout, and managed deployment are implemented and verified.
Wafish-issued API tokens are implemented and verified. Priorities 6–7 remain approved and pending.
R56 and broader provider certification remain deferred.
Source files establish implementation status. Branch names and previous discussions do not establish completion.

Complete each task only after implementation and acceptance checks pass.
Record compatibility impact and verification with the change. Retain task IDs when priorities change.
Publication requires a separate release decision and verification of the exact artifacts.

<a id="r56"></a>

## R56: Reconcile the release version and package publication

Status: DEFERRED. Publishing automation is implemented; release reconciliation and confirmed publication remain separate work.

Current: Workflows derive versions from release tags or manual inputs. Local builds default to `0.0.0-dev`.
Package verification covers 24 package projects. This source review does not establish their current publication status.

Remaining: Verify package feeds, existing versions, release tags, source identity, registry configuration, and release assets.
Align metadata and installation examples with the selected release. Preserve published versions and release history.

Acceptance: The exact release artifacts pass isolated consumer and supported-platform checks.
Published packages match the selected source and version. Record the released compatibility baseline after publication.

Source entry points:

- [Publication workflow](.github/workflows/publish-packages.yml) — release and manual triggers.
- [Publication preparation](scripts/prepare-publication.py) — version validation, package selection, and artifact manifests.
- [Package verification](scripts/verify-packages.py) — API checks and isolated consumers.
- [Package metadata](src/Directory.Build.props) — local version defaults and package properties.


## EL01-EXT: Extend external visitor login

Status: APPROVED. The existing OIDC session and downstream API implementation is complete.
GitHub login and priorities 1–7 are implemented. Broader provider certification remains deferred.

Current: Site profiles select OIDC or direct GitHub providers. Route bindings enforce visitor cookies, provider tokens, or Wafish-issued API tokens.
Explicit live-provider management supports drafts, deployment groups, leased callbacks, and session invalidation.
Optional account linking supports verified ownership, explicit consent, stable account IDs, and account-wide session revocation.
See [account endpoints](src/Wafish.Plugin.ExternalLogin/ExternalLoginRuntime.Accounts.cs) and [durable recovery](src/Wafish.Plugin.ExternalLogin/VisitorAccountCoordinator.cs).
See [provider management](src/Wafish.Plugin.ExternalLogin/VisitorProviderManager.cs) and [administration](src/Wafish.Administration/Management/VisitorProviderAdministration.cs).
Redis shares encrypted sessions and refresh ownership. The optional Aspire profile verifies Keycloak and two gateway replicas.

Remaining decisions:

| Extension | Rethink before implementation | Source entry point |
| --- | --- | --- |
| Broader provider certification | Real Google and Microsoft tenant tests, consent behavior, resource scopes, and refresh requirements. | [Browser checks](scripts/check-external-login.mjs) |

Acceptance: Each extension defines its identity and token trust boundaries before adding implementation.
Add provider-specific positive and negative tests. Preserve administration isolation and existing route authorization.
Certificate issuance remains infrastructure-owned. Shared parent-domain cookies and browser token export are outside the current contract.

## ExternalLogin Redis Cluster compatibility

Status: DEFERRED. Session logout uses bounded multi-key Lua within one Redis logical database.
Redis Cluster requires a compatible hash-slot layout and an explicit migration for existing session keys.
Acceptance: Store, renew, refresh, revoke, and legacy migration remain atomic across supported topologies.
Source: [Session scripts](src/Wafish.Plugin.ExternalLogin/VisitorSessionScripts.cs).
