# Approved visitor login and internal enhancements

Approved: 2026-11-28. Deliver each item on a feature branch with its own PR.
Do not mark items complete before implementation and acceptance checks pass.

Status: COMPLETE. GitHub login and priorities 1–7 are implemented and accepted.
PRs #65–#74 were merged into `main` on 2026-11-28. The sections below retain the approved implementation requirements.

| Order | Item | Source entry point |
| --- | --- | --- |
| First | Direct GitHub login | [Provider registration](../src/Wafish.Plugin.ExternalLogin/ExternalLoginExtensions.cs) |
| 1 | G06-FULL: principal transformation | [Gateway pipeline](../src/Wafish.Runtime/GatewayPipelineExtensions.cs) |
| 2 | G01-EXT: advanced aggregation | [Aggregation handler](../src/Wafish.Plugin.Aggregation/AggregationHandler.cs) |
| 3 | EL01-EXT: logout across sessions | [Session store](../src/Wafish.Plugin.ExternalLogin/RedisVisitorSessionStore.cs) |
| 4 | IDEA-01: controller and managed gateways | [Administration registration](../src/Wafish.Administration/AdministrationServiceCollectionExtensions.cs) |
| 5 | EL01-EXT: Wafish-issued API tokens | [API authorization](../src/Wafish.Plugin.ExternalLogin/ExternalLoginRuntime.cs) |
| 6 | EL01-EXT: live provider management | [Provider catalog](../src/Wafish.Plugin.ExternalLogin/ExternalLoginOptions.cs) |
| 7 | EL01-EXT: account linking | [Provider catalog](../src/Wafish.Plugin.ExternalLogin/ExternalLoginOptions.cs) |

## GitHub

Keep one ExternalLogin plugin with OIDC and GitHub adapters. Existing profiles default to OIDC.
Use fixed public GitHub endpoints, authorization code flow, state, PKCE S256, and verified numeric user IDs.
Do not request repository permissions or identify users by email. Discard tokens after identity verification.
Preserve Redis sessions, secure cookies, administration isolation, callback paths, and local-return validation.
Add ClientIdReference; require exactly one literal or referenced client ID.
Add a GitHub Aspire profile with gateway, static site, and Redis; do not start Keycloak.
Use AppHost secrets Parameters:github-client-id and Parameters:github-client-secret.
Forward GITHUB_CLIENT_ID and GITHUB_CLIENT_SECRET to the gateway.
Local callback: https://localhost:7443/_wafish/auth/callback/website/github.
Report credential readiness after checks. GitHub support API access follows priority 5.

## 1. Principal transformation

Add a compatible claims-transform schema for add, replace, and remove rules with explicit identity/claim selectors.
Support literal values and claim copies. Clone principals; never mutate tickets or shared authentication state.
Transform after authentication and before native authorization, route authorization, quotas, and downstream mappings.
Support explicit policy schemes, visitor sessions, host IClaimsTransformation, and internal children.
Generated claims use a Wafish issuer and retain source provenance. Preserve authentication and name/role claim types.
Never authenticate anonymous identities. Apply rules once per request/revision.
Children start from isolated authenticated principals. Hold one snapshot lease through policy execution and forwarding.

## 2. Advanced aggregation

Use three PRs: dependent reads, writes/streaming, then caching. Preserve schema v1 behavior.
Schema v2 supports bounded DAGs, stable route IDs, and JSON Pointer inputs from earlier results.
Reject cycles/nested aggregates. Retain concurrency, child-count, deadline, and byte bounds.
Add declarative JSON composition and named host-registered composers, without executable configuration scripts.
Default to complete success; optional children can return explicit partial envelopes.
Authorization/quota failures fail the request. Never expose backend error bodies.
Opt-in writes require unsafe parent methods, applicable CSRF checks, and bounded JSON bodies.
Report completed, failed, skipped, and uncertain writes. Do not retry uncertain writes or promise rollback.
Stream completed child JSON as NDJSON events with a final summary; authorize before execution.
After headers, report later failures through terminal events.
Cache successful buffered reads only, partitioned by revision, inputs, and authorization identity.
Recheck authorization before cache hits. Exclude writes, partial responses, and streaming from caching.
Use additive execution contracts. Retain runtime ownership until every child finishes or stops.

## 3. Logout

Keep single-session logout. Add explicit logout of all website sessions for one provider identity.
Index sessions by site/provider/issuer/subject/provider-session ID.
Validate OIDC backchannel signatures, issuer, audience, timestamps, events, and replay identifiers.
Revoke atomically; refresh cannot resurrect sessions. Offer provider logout where supported.
Local logout succeeds if remote logout fails. GitHub logout ends Wafish sessions only.

## 4. Controller and gateways

Support one controller with multiple gateways and deployment groups. Preserve combined deployment modes.
Controller-owned SQLite stores configuration, enrollment, rollouts, and audits.
Gateways poll HTTPS using infrastructure-issued client certificates and explicit enrollment.
Rotate/revoke certificates and authorize each operation. Keep secrets/signing keys on gateways; distribute references only.
Version protocol/payloads. Track desired, downloaded, and active revisions separately; reject stale writes.
Validate before atomic activation. Preserve active revisions on failure.
Disconnected gateways retain durable last-known-good configuration across restarts; otherwise fail readiness.
Expose disconnection/partial rollout in administration. Support canaries, explicit rollout, and new-revision rollback.
Bound telemetry queues and identify each gateway.

## 5. Wafish API tokens

Add provider-forwarding and Wafish-issued modes; preserve provider forwarding as the compatibility default.
Establish opaque durable website account IDs before issuing tokens, using a SQLite repository abstraction.
Combined hosts own the repository; managed gateways call the authenticated controller identity service.
Resolve accounts during login. Existing sessions survive controller outages; new resolution fails cleanly.
Issue audience-specific RS256 JWTs lasting at most five minutes, with explicit application scopes and unique token IDs.
Use secret references for signing keys. Publish JWKS and retain verification keys through rotation.
Scopes come from application policies, never GitHub OAuth grants.
Inject tokens only for configured destinations; never export them to browsers.
Logout stops issuance; existing tokens expire normally. Update the support API sample with strict JWT/scope validation.

## 6. Live provider management

Implemented and accepted on 2026-11-28. See [configuration](visitor-provider-management.md).

Require explicit opt-in and startup-profile import. Add protected administration APIs and UI.
Support validation, creation, activation, disabling, and deletion; store secret references only.
Activate immutable generations atomically through deployment groups; retain leased generations for pending callbacks.
Disabled providers cannot complete callbacks. Identity-setting changes invalidate sessions; credential rotation preserves identity.
Show persisted/active revisions separately.

## 7. Account linking

Implemented and accepted on 2026-11-28. See [configuration and recovery](visitor-account-linking.md).

Keep accounts website-scoped. Uniquely map site/provider/issuer/subject to opaque account IDs.
Require session, CSRF, recent authentication, explicit consent, and proof of the second identity.
Bind linking state to the initiating account/session. Reject identities linked elsewhere; never merge by email.
Unlinking requires recent authentication and cannot remove the final login method.
Invalidate affected sessions after changes. Preserve account/JWT subjects; never union provider permissions automatically.
Add a visitor account page showing linked providers and permitted actions.

## Acceptance and exclusions

Test callback/identity failures, denied consent, replay, CSRF, session privacy, logout, expiry, and replicas.
Test principal isolation, scheme selection, idempotence, policy order, and snapshot replacement.
Test DAG cycles, partial reads, uncertain writes, cancellation, stream failures, and cache isolation.
Test logout replay/refresh races, controller recovery/revocation/rollouts, JWT trust/rotation, and concurrent provider/account changes.
Use local provider fixtures in CI. Real GitHub browser checks require user-supplied credentials.
Run scoped executable regression suites, required full suites, package compatibility, affected UI checks, and required coverage.
Update [GitHub issues](https://github.com/hallojoe/wafish/issues) and maintained documentation per delivery. Retain archive evidence and source references.

Publication, Google/Microsoft certification, cross-site cookies, browser token export, controller HA, certificate issuance,
continuous child streams, and distributed transactions remain excluded.

## Completed delivery order

All approved deliveries passed their recorded acceptance checks. The PRs were merged in this order.

| PR | Delivery |
| --- | --- |
| [65](https://github.com/hallojoe/wafish/pull/65) | Direct GitHub login |
| [66](https://github.com/hallojoe/wafish/pull/66) | Principal transformation |
| [67](https://github.com/hallojoe/wafish/pull/67) | Dependent aggregation reads |
| [68](https://github.com/hallojoe/wafish/pull/68) | Aggregation writes and streaming |
| [69](https://github.com/hallojoe/wafish/pull/69) | Aggregation caching |
| [70](https://github.com/hallojoe/wafish/pull/70) | Logout across sessions |
| [71](https://github.com/hallojoe/wafish/pull/71) | Controller and managed gateways |
| [72](https://github.com/hallojoe/wafish/pull/72) | Wafish-issued API tokens |
| [73](https://github.com/hallojoe/wafish/pull/73) | Live provider management |
| [74](https://github.com/hallojoe/wafish/pull/74) | Visitor account linking |

All listed PRs are merged. Provider certification and the documented infrastructure exclusions remain separate work.
