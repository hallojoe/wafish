# Wafish.Ingress (prototype)

Compiles a deliberately limited provider-neutral direct-routing model into Caddy JSON and Traefik YAML (JSON flow syntax). It is not connected to the existing gateway, administration, or Aspire publication pipeline. Existing YARP behavior is untouched. No dependencies outside the .NET base libraries.

## Run

From the repository root, using the SDK selected by global.json:

    dotnet run --project tests/Wafish.Ingress.Regression/Wafish.Ingress.Regression.csproj

## Boundaries

- Only exact hostnames, HTTP origin destinations and round-robin routing are modeled. No automatic translation of existing YARP routes or plugins is attempted; a future adapter must reject every unsupported match, transform or policy before allowing direct routing.
- Caddy output replaces the entire running configuration. Use only with an explicitly dedicated Caddy instance; configure the admin listener, storage and bootstrap appropriately. Do not expose its management API publicly.
- Traefik needs a configured HTTPS entry point, certificates or ACME resolver, and a watched dynamic directory. The file writer owns only wafish-managed.yaml. Use a single authorized writer and a dedicated directory or configuration namespace.
- File delivery is not proof of Traefik activation. Desired/applied revisions, provider verification, drift detection, rollback and health checks still need implementation.
- No Aspire networking or certificate trust setup is included. Tests here are structural, not live proxy acceptance tests.

Next: introduce a fail-closed adapter at the existing snapshot publication boundary; preserve YARP by default; model route execution ownership explicitly; implement provider status/reconciliation; add both Aspire resources and common live tests before enabling production routes.

An opt-in Aspire IngressSmoke profile now supplies isolated native proxy fixtures. The separate [adapter](../Wafish.Ingress.Adapter/README.md) provides a read-only projection of active Wafish hosts to a Wafish proxy origin. Neither enables external deployment of live Wafish configuration.
