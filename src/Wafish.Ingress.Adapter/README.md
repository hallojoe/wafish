# Wafish.Ingress.Adapter (prototype)

Read-only bridge from Wafish's existing immutable gateway snapshots to the native ingress compilers. It captures the current snapshot once, intersects exact host matches with an explicit operator allowlist, and forwards each selected hostname only to a supplied Wafish proxy origin. Cluster destinations are intentionally never copied. Multiple paths on a hostname remain handled by YARP and its plugins.

The preview does not apply configuration, mutate snapshots, expose an administration endpoint, or enable direct routing. It is not safe to deploy against a combined management/proxy listener. Before activation, a later integration must verify the proxy-only endpoint, configure trusted forwarded headers and TLS behavior, and handle external activation and reconciliation.

Run the shared regression executable from the repository root:

    dotnet run --project tests/Wafish.Ingress.Regression -c Release

GatewayIngressSynchronizer adds explicit, revision-bound deployment to the existing coordinator. Preview remains side-effect-free. It reports a snapshot conflict if the active configuration changes while an external deployment is in flight; this does not assert rollback. The optional [administration bridge](../Wafish.Ingress.Administration/README.md) restricts the initial supported topology to a dedicated loopback proxy endpoint.

The synchronizer checks the operator's expected active snapshot version, then uses a separate monotonic native deployment sequence. A host may supply the coordinator's optional deployment journal with a stable scope and exclusive writer. Identical native configuration is checked before any write, even after restart. Preview revision identifies the current gateway snapshot; deployment status revisions identify native deployments, and the numbers need not be equal. Snapshot version is still process-local: clients must refresh their preview after reconnecting or restarting Wafish.

## Explicit native application ownership

NativeIngressOwnership composes separately declared native applications with existing Wafish-inline host projections. Direct destinations are never taken from Wafish route/cluster records, including routes with no currently active plugin. A direct application explicitly opts out of all Wafish request-time policies. The projection rejects overlapping, wildcard, hostless or ambiguous Wafish hostname claims when native ownership is configured. NativeIngressOwnershipCompiler is an optional snapshot-compiler decorator that performs the same check before and after compilation; hosts must register it as the sole snapshot compiler before enabling direct ownership. Do not configure a direct route through this adapter until the reservation is enforced across every mutation and provider restart path. The default sample still does not activate direct routes. Ownership configuration is trusted host configuration, not an operator-editable database record.

The opt-in integrated hybrid fixture registers both the ownership compiler and the final ownership publisher guard. It starts with a separate native-only sample backend and leaves existing Wafish-owned hostnames inline. This guards compiled and final snapshot publication, but does not yet establish complete production mutation, restart or provider transition guarantees.
