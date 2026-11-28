# Wafish.Plugin.Aggregation

`request-aggregation` combines GET JSON routes into one JSON response.
Schema 1 uses independent children. Schema 2 also supports dependent reads and explicit partial results.
Bind it to a GET-only route without a cluster. Child references use stable route UIDs.
Aggregate requests cannot contain a body.
Select child routes by name in the dashboard. Their UIDs remain stable when names change.

```json
{
  "children": [
    { "name": "profile", "routeUid": "<profile-route-uid>", "path": "/profiles/{route.id}" },
    {
      "name": "orders",
      "routeUid": "<orders-route-uid>",
      "path": "/orders",
      "query": [{ "name": "customer", "value": "{route.id}" }],
      "forwardHeaders": ["X-Correlation-ID"]
    }
  ],
  "maxChildren": 4,
  "parallelism": 4,
  "timeoutSeconds": 10,
  "maxChildBytes": 1048576,
  "maxCombinedBytes": 4194304
}
```

Path and query templates accept `{route.name}` and `{query.name}`.
Missing, ambiguous, oversized, or unsafe inputs return 400. Path values are encoded as individual segments.
The matched child route must equal the configured UID. Local paths cannot select administration endpoints or another route.

Schema 1 finishes all child authorization checks before forwarding begins.
Schema 2 authorizes each resolved dependency level before forwarding that level.
Earlier reads can finish before a later authorization denial. Buffered data is discarded on denial.
Children preserve authentication credentials, route authorization, WAF, quotas, claims mappings, retry, and destination policies.
Parent quotas apply once. Child quotas apply to each child execution.
See [internal execution](../Wafish.Runtime/README.md#internal-route-execution) for host integration limits.

Every child must return successful UTF-8 JSON. A 204 response becomes `null`.
The response uses child names as properties and `Cache-Control: no-store`.
Child headers and cookies are not copied. Invalid JSON, unsupported encodings, transport errors, and size failures return 502.
Policy failures retain 401, 403, or 429. Deadlines return 504; admission failures return 503.
Required failures cancel and join siblings. Schema 1 never returns partial data.
Backend error bodies are never returned.

Limits default to four children, four parallel calls, ten seconds, 1 MiB per child, and 4 MiB combined.
Maximum values are eight children, eight parallel calls, sixty seconds, 4 MiB per child, and 16 MiB combined.
Each host allows sixteen active aggregates and reserves at most 64 MiB for raw response buffers.
Reservations include internal buffers and returned byte arrays. JSON parsing and framework overhead are additional bounded costs.

Configuration validation rejects missing targets, self-reference, nested aggregates, and redirect targets.
Referenced routes cannot be deleted or changed incompatibly unless the same change set repairs their references.
Changes to referenced route matching require an updated child request in that change set.
Aggregate parents cannot use redirects, retries, response caching, or claims transforms.
Disabling a binding leaves its clusterless route unavailable.

Metrics use `wafish.aggregation.requests` with bounded status tags. Claim values and response bodies are excluded.
Writes, streaming, and aggregate caching remain pending.

Entry points: [compiler](AggregationCompiler.cs), [graph compiler](AggregationGraphCompiler.cs),
[graph handler](AggregationGraphHandler.cs), and [admission](AggregationAdmission.cs).
Verify the `aggregation`, `aggregate-graphs`, and `internal-routes` regression groups.

## Schema 2 dependent reads

Set the binding's `schemaVersion` to `2`. Use the binding API or dashboard JSON editor for these fields.
The dashboard's dedicated child editor covers schema 1 fields.

```json
{
  "children": [
    { "name": "lookup", "routeUid": "<lookup-route-uid>", "path": "/lookup/{route.id}" },
    {
      "name": "orders",
      "routeUid": "<orders-route-uid>",
      "path": "/orders/{result.customer}",
      "inputs": [{ "name": "customer", "child": "lookup", "pointer": "/customer/id" }],
      "optional": true
    }
  ],
  "allowPartial": true,
  "composition": {
    "customer": { "child": "lookup", "pointer": "/customer" },
    "orders": { "child": "orders", "pointer": "/items" }
  }
}
```

Inputs select scalar JSON values using JSON Pointer. Inputs also establish dependencies.
Use `dependsOn` for ordering without result substitution. Cycles and unknown dependencies fail activation.
Path inputs must be safe individual segments. Query values receive normal query encoding.
Pointer escapes are `~0` for `~` and `~1` for `/`. Empty pointers select the entire result.
All levels retain one routing revision, including during configuration changes.

Partial results require `allowPartial: true` and `optional: true` on the failed child.
Optional dependants are skipped when their dependency fails. Required dependants fail the request.
Authorization and quota failures always fail the request, including optional children.
Partial mode always returns `{ "complete": true|false, "results": {...}, "errors": [...] }`.
Errors contain child names, status codes, and fixed public codes. Complete mode returns only composed results.
Without `composition`, results use child names. Missing optional children are omitted.

Hosts can register thread-safe singleton implementations of `IAggregateComposer`.
Set `composer` to a registered name instead of `composition`. Unknown names fail activation.
Composers receive immutable JSON values and must observe cancellation. They cannot be supplied through configuration scripts.
Final JSON, including envelope framing, must fit `maxCombinedBytes`.
Schema 2 reserves additional bounded memory for result parsing and composition.
