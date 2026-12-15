# Native ingress implementation status

Branch: feature/native-ingress-providers. Draft [PR #97](https://github.com/hallojoe/wafish/pull/97). Status recorded 2026-12-13.

## Goal

Wafish owns configuration and orchestration. Caddy and Traefik are equal native execution targets for ingress functions; preserve existing YARP installations and never bypass Wafish security implicitly.

## Evidence

- 18723af: portable model, compilers and deployment writers.
- 4d5ea76: snapshot preview adapter and Aspire smoke profile.
- 4c33ab3: deployment coordinator and provider observations.
- 00eb3f7 and ed585ed: regression runner and live Docker acceptance checks in PR CI.
- b81adfa: explicit snapshot synchronization and protected administration bridge.
- 044d2aa: optional persistent deployment journal and read-only recheck. Both application and website checks passed ([CI run](https://github.com/hallojoe/wafish/actions/runs/49163681371)).
- This change: independent native deployment sequence; identical configuration re-observed before writing; restart regression coverage. CI pending at time of record.

## Open work (in dependency order)

- Wire explicit provider registration into SampleGateway, preserving default YARP behavior.
- Add an isolated Aspire scenario that exercises the actual Wafish administration and proxy listener, not only disposable native fixtures.
- Define production configuration ownership, private management endpoint permissions, trusted forwarded headers and TLS/certificate lifecycle.
- Implement automatic reconciliation only with explicit enablement, durable state, retry/backoff, audit and drift policy.
- Surface provider, desired configuration, deployment state, preview and explicit synchronization in React UI.
- Define direct-route ownership and transition semantics. Never publish direct routes from arbitrary YARP configuration; unsupported matches, transforms, plugins, global policies and security changes must fail closed. Native direct routing currently works only for standalone fixture configuration.
- Add cross-provider coverage for protected routes, restart, drift, failure and rollback, then review and verify before merge or release.

## Current limitations

The adapter deliberately forwards all approved existing gateway hostnames through Wafish. Native deployment is explicit, not automatic. The API requires a separate loopback proxy listener; the sample does not yet register it by default. Persistent journal is opt-in and single-writer. The latest status is not a continuous traffic health guarantee. Existing YARP runtime is untouched.

## Integrated sample increment

The next commit adds an opt-in development-only SampleGateway composition and IngressGateway Aspire profile for either local native executable. It preserves the proxy-only loopback boundary, uses generated administration credentials and separate topology state, and exposes only the sample GET endpoint through the native proxy. Caddy supports a high-port loopback listener without modifying system trust. Container-based IngressSmoke remains available. Build and live integrated profile verification are pending; production deployment and direct route ownership remain open.

## React administration increment

The optional native ingress workspace uses authenticated capability discovery, the existing shared API client, read-only provider and revision status, hostname preview, and explicit revision-bound synchronization. Component tests cover confirmation, conflict recovery and unavailable status. The provider selection and allowlist remain host configuration; automatic reconciliation and direct routing are not enabled. CI and component verification are pending for this increment.

Integrated sample commit b356ebe failed CI compilation because two integer port interpolations selected Aspire's reference-expression overload (CS0315). The correction uses ordinary strings. The PR build now also runs the native ingress React component tests. Latest CI verification remains pending.

## Automatic reconciliation increment

Added conservative coordinator reconciliation with serialized manual/automatic deployment, explicit first approval, no automatic drift repair, verification of the known prior configuration before writes, and safe restart behavior. SampleGateway has an opt-in development-only worker (`Ingress__AutomaticReconciliation=true`) with bounded polling/backoff and transition audit entries. Structural tests exercise both compiler targets and restart behavior. Direct route ownership, production shared-provider concurrency, and integrated live verification remain open. CI pending for this increment.

## Explicit direct ownership increment

The previous reconciliation commit dc3619c passed application and website CI ([run](https://github.com/hallojoe/wafish/actions/runs/49169685140)). This increment introduces independent native application declarations, hybrid projection, execution ownership in preview records and a snapshot compiler decorator that rejects conflicts before and after compilation. Direct native destinations are not inferred from existing YARP configuration or an absence of plugin bindings. Regression coverage exercises both compilers and rejects overlaps, hostless routes, wildcards and ambiguous port-qualified hosts. Host registration of the ownership decorator, live hybrid sample and all mutation/restart-path verification remain open; the default integrated profile does not yet activate native direct applications. CI pending.

## Hybrid composition increment

Commit 7390929 passed both CI checks ([run](https://github.com/hallojoe/wafish/actions/runs/49172366971)). This increment activates a separately declared native direct application in the opt-in integrated hybrid fixture, installs compiler and final snapshot publication ownership guards, distinguishes native direct and Wafish inline execution in the UI, and documents live checks. The direct fixture is a separate process with a restricted development endpoint; existing YARP routes are not converted. The fixture clears its owned Traefik file at startup. CI and actual integrated live checks remain pending. Production lifecycle and all mutation paths still require verification.

Added a Linux Docker-host-network acceptance script for the actual SampleGateway and two SampleLocalService processes, exercising both providers through the authenticated administration API. It checks explicit ownership in the preview, unauthenticated mutation denial, actual direct/inline response identity, and administration path isolation. The test is now in PR CI; results pending. It tests the same sample composition directly, not the Aspire orchestration process itself.

## Native health checks increment

Added portable active HTTP health-check configuration and explicit equal-weight round robin policy, native Caddy and Traefik mappings, conservative validation, Traefik probe configuration observation, structural checks and live unavailable-backend exclusion checks. No change to existing Wafish inline health semantics. Weighted or other balancing policies are not yet supported; live recovery and UI configuration remain open. CI pending.

## Managed application selection increment

Host-approved native application catalog selections can be persisted separately from the immutable hostname reservations. New managed catalogs start disabled. Operators stage enable/disable changes using a selection revision, and explicitly synchronize both the reviewed snapshot and selection revisions. No arbitrary destinations or ownership changes are accepted. Automatic reconciliation is disabled for staged managed selections. API and regression coverage added; React selection editor and broader production catalog lifecycle remain open. CI pending.

The health-check commit ca7724c passed the solution build, structural regressions, React tests and both live native health-check tests. The integrated hybrid test timed out because the preview/status route handlers were bound to RequestDelegate (ASP0016), discarding their IResult. This correction explicitly selects the route-handler overload, adds the catalog editor, and exercises managed selection in the live test. Full integrated CI remains pending.

## File certificate lifecycle increment

Commit a1b62fc passed both application and website CI, including the actual hybrid SampleGateway checks for both providers ([run](https://github.com/hallojoe/wafish/actions/runs/49248099077)).

Added explicit host-owned PEM references for exact active hostnames, fail-closed missing/extra binding and path validation, Caddy and Traefik compilation, and a separate trusted TLS handshake probe with expected SHA-256 leaf fingerprint and expiry. New immutable paths allow explicit rotation without including private key bytes in Wafish configuration. Existing TLS defaults, YARP and the development SampleGateway remain unchanged. Structural regressions and two-generation private-CA live tests have been added to the existing CI suite; validation is pending at the time of this record.

Provider configuration observation is not TLS verification, and the file certificate mode is not exposed through the administration API. Certificate provisioning/ACME, host integration, rotation scheduling, certificate evidence UI, production management isolation and forwarded-header trust remain open. No production deployment or release is authorized.

## Provider-owned ACME increment

Commit 4c5ccc3 passed both CI jobs, including trusted file certificate handshakes, rotation, hostname/fingerprint/chain verification and both integrated hybrid gateway checks ([run](https://github.com/hallojoe/wafish/actions/runs/49566876030)).

Added an explicit host-owned ACME profile with a copied exact-name issuance allowlist, required HTTPS directory/contact/storage, optional private CA endpoint root, mutually exclusive certificate modes and TLS-ALPN-01. Caddy uses its complete runtime automation/storage configuration; Traefik generates a matching startup resolver and dynamic router references. The native providers own issuance and renewal; Wafish does not receive keys or account state. A separate trusted observation reports the currently served leaf fingerprint and expiry without pinning a prior ACME certificate. No arbitrary issuance is exposed through administration and default YARP and development sample behavior are unchanged.

Structural and private Pebble CA acceptance checks are in CI. The fixture verifies real challenge validation, trusted HTTPS and persistent restart of both native providers, without external ACME requests. CI is pending for this increment. Time-advanced renewal, production host integration, monitoring and UI, certificate removal/revocation lifecycle, management and forwarded-header trust remain open.
