# Claims transform

`claims-transform` maps authenticated claims into downstream requests and can transform a request-owned principal.
Bind it to a route through the plugin editor. The host authenticates requests; the plugin does not validate credentials.

## Schema 1: Downstream mappings

```json
{
  "pathTemplate": "/tenants/{tenant}/orders",
  "mappings": [
    { "claim": "tenant_id", "target": "Path", "name": "tenant" },
    { "claim": "sub", "target": "Header", "name": "X-User-Id" },
    { "claim": "locale", "target": "Query", "name": "language", "required": false }
  ]
}
```

Required defaults to true. Optional mappings remove the target when the source is absent.
Path mappings are always required. Multiple distinct source values reject the request.
Targets replace existing values. Mapping never alters inbound routing or `HttpContext.User`.
Unauthenticated requests challenge; invalid or missing required claims return 403 before forwarding.

Use 1–32 mappings. Values are limited to 4 KiB each and 16 KiB combined.
Targets use letters, digits, underscores, and hyphens. Path values cannot contain separators, percent escapes, or dot segments.
Protected host, credential, framing, connection, and forwarding headers cannot be targets.
Native transforms cannot write the same configured target. Invalid configuration is rejected before persistence.

## Schema 2: Principal rules

Select schema version 2 in the plugin editor. Supply 1–32 principalRules, with optional downstream mappings.

```json
{
  "principalRules": [
    { "action": "Add", "authenticationType": "Bearer", "claim": "scope", "sourceClaim": "permissions", "sourceIssuer": "https://identity.example.com" },
    { "action": "Replace", "authenticationType": "Bearer", "claim": "role", "value": "visitor" }
  ],
  "mappings": [{ "claim": "role", "target": "Header", "name": "X-Visitor-Role" }]
}
```

AuthenticationType selects exactly one authenticated ClaimsIdentity. It is case-sensitive and is not necessarily the scheme name.
Read this value from your host's authenticated identity. Multiple matches fail closed.
Add and Replace require exactly one value or sourceClaim. Remove accepts neither.
Issuer filters existing target claims for Replace/Remove. SourceIssuer filters copied claims.
Required defaults to true. Missing required identities, sources, or removal targets return 403.
Optional missing matches are skipped. Ambiguous source values always fail.
Generated values are bounded to 4 KiB each and 16 KiB total.
Generated claims use `urn:wafish:claims-transform` as issuer. Copies retain OriginalIssuer and a `wafish:source-issuer` property.
Rules preserve authentication type and name/role claim types. They cannot authenticate anonymous identities.
Role checks use the identity's configured role claim type.

The runtime clones principals after host authentication and IClaimsTransformation, before native and route authorization.
Repeated evaluation reuses the request's result. Shared authentication principals and stored visitor tickets remain unchanged.
Internal children receive isolated authenticated principals and apply their own rules.
Downstream mappings observe the transformed principal. Request configuration and plugin resources remain leased through execution.
Configuration replacement affects later requests; requests already in authorization retain their captured revision.

Use UseWafishGateway with built-in authorization and proxy policies. Unsupported custom pipelines reject schema 2.
Register custom IPolicyEvaluator implementations before AddWafishRuntime so the runtime can wrap them.
Replacing the evaluator afterward makes principal-rule requests return 503.
Schema 1 retains its original downstream-only behavior.
