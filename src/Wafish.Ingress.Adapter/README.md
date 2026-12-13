# Wafish.Ingress.Adapter (prototype)

Read-only bridge from Wafish's existing immutable gateway snapshots to the native ingress compilers. It captures the current snapshot once, intersects exact host matches with an explicit operator allowlist, and forwards each selected hostname only to a supplied Wafish proxy origin. Cluster destinations are intentionally never copied. Multiple paths on a hostname remain handled by YARP and its plugins.

The preview does not apply configuration, mutate snapshots, expose an administration endpoint, or enable direct routing. It is not safe to deploy against a combined management/proxy listener. Before activation, a later integration must verify the proxy-only endpoint, configure trusted forwarded headers and TLS behavior, and handle external activation and reconciliation.

Run the shared regression executable from the repository root:

    dotnet run --project tests/Wafish.Ingress.Regression -c Release

GatewayIngressSynchronizer adds explicit, revision-bound deployment to the existing coordinator. Preview remains side-effect-free. It reports a snapshot conflict if the active configuration changes while an external deployment is in flight; this does not assert rollback. The optional [administration bridge](../Wafish.Ingress.Administration/README.md) restricts the initial supported topology to a dedicated loopback proxy endpoint.

The optional deployment journal in Wafish.Ingress is not automatically used here. Snapshot versions must have an explicit restart-stable revision identity before enabling it for the gateway synchronizer.
