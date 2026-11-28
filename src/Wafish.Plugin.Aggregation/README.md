# Wafish.Plugin.Aggregation

`request-aggregation` combines GET JSON routes into one JSON response.
Schema 1 uses independent children. Schema 2 also supports dependent calls, explicit writes, partial results, and NDJSON output.
Read aggregates bind to a GET-only route without a cluster. Child references use stable route UIDs.
Read aggregate requests cannot contain a body.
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
Schema 2 can cache complete buffered reads with explicit policy replay.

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

## Explicit writes

Schema 2 writes require `allowWrites: true` and a POST, PUT, PATCH, or DELETE parent route.
All aggregate routes remain clusterless. Child methods default to GET.
Select bounded JSON bodies from the parent or an earlier result:

```json
{
  "allowWrites": true,
  "maxRequestBytes": 262144,
  "children": [
    {
      "name": "ticket",
      "routeUid": "<create-ticket-route-uid>",
      "path": "/tickets",
      "method": "POST",
      "body": { "source": "parent", "pointer": "/ticket" }
    },
    {
      "name": "notification",
      "routeUid": "<notify-route-uid>",
      "path": "/tickets/{result.id}/notify",
      "method": "POST",
      "inputs": [{ "name": "id", "child": "ticket", "pointer": "/id" }],
      "body": { "source": "result", "child": "ticket", "pointer": "" }
    }
  ]
}
```

Parent JSON and each selected child body share `maxRequestBytes`: default 256 KiB, maximum 1 MiB.
A body requires UTF-8 JSON. Unused parent bodies are rejected.
Parent and child authentication policies still apply. Visitor-cookie writes require the existing Origin and CSRF proof.
Internal writes preserve that proof. Native cookie hosts must enforce their own applicable CSRF policy on the parent.
Child retry bindings are rejected for writes. The aggregator never retries a child.

Writes return an outcome envelope with `type: "summary"`, `complete`, `status`, `results`, and `outcomes`.
Each outcome identifies its child, method, state, status, and public error code.

| State | Meaning |
| --- | --- |
| `completed` | The upstream returned success. Result validation can still fail. |
| `failed` | Preparation or policy rejected the call, or a read failed. |
| `skipped` | The call did not start, including calls blocked by a failed dependency. |
| `uncertain` | A dispatched write lacked a successful acknowledgement. Its side effects can exist. |

Required failures stop new work and join existing calls. Some parallel writes can already have completed.
Optional failures require both `allowPartial` and child `optional`. The envelope then reports `complete: false`.
Authorization and quota failures fail the aggregate and remove buffered results.
There is no distributed rollback or durable outcome ledger. A disconnected client can lose the response.
Applications must resolve uncertain outcomes before retrying. Backend error bodies are never included.
Writes use named child results; declarative composition and custom composers remain available for buffered reads.

## NDJSON output

Set `stream: true` on a schema 2 read or write aggregate.
Each completed, validated child result is flushed as one `application/x-ndjson` line:

```json
{"type":"result","child":"ticket","status":201,"result":{"id":42}}
{"type":"summary","complete":true,"status":200,"results":null,"outcomes":[{"child":"ticket","method":"POST","state":"completed","status":201,"code":null}]}
```

The final line always identifies completion or failure when the connection remains writable.
After headers start, HTTP status cannot change. Consumers must inspect the terminal summary's status and `complete` value.
Earlier result events cannot be retracted after a later authorization denial.
Missing terminal summaries mean the response did not complete. Do not infer that writes were rolled back.
Slow clients apply backpressure. Deadlines cancel child work and reserve one second for a terminal summary.
Client disconnection cancels and joins work. Continuous upstream streams are not supported.
Streaming does not use custom composition. Responses remain `Cache-Control: no-store`.

Write and stream modes require at least 4096 `maxCombinedBytes` for bounded outcome reporting.
Streaming includes event framing and the final summary in its total output budget.
Entry point: [workflow handler](AggregationWorkflowHandler.cs). Verify with the `aggregate-workflows` regression group.

## Aggregate response cache

Set `cacheSeconds` to 1–300 on a schema 2 buffered read aggregate. Omit it to disable caching.
Writes, streaming, partial-result mode, and child response-cache bindings cannot use aggregate caching.
Native child output-cache policies are also excluded.

```json
{
  "cacheSeconds": 30,
  "children": [
    { "name": "profile", "routeUid": "<profile-route-uid>", "path": "/profiles/{route.id}" }
  ]
}
```

Only complete successful results enter the host-local cache. There is no shared cache between gateway replicas.
Keys hash configuration revision, compiled configuration, request inputs, host, client IP, identities, and forwarded header values.
Cookies and authorization credentials always partition entries. Keys never contain plaintext claims or credentials.
Oversized or unsupported identity state bypasses caching. Configuration changes select a different cache key.

Cache hits prepare every saved child request again. Native authorization, principal rules, and route authorization run again.
The regular request pipeline also runs WAF, quota, timeout, and custom middleware checks.
Saved child responses replace network forwarding only after those checks.
Policy denials discard stored results. Changed child identities invalidate the entry and return 503 once.
The next request performs fresh reads. No stale result is returned during that transition.

Upstream `no-store`, `no-cache`, `private`, Set-Cookie, Vary, and Pragma prevent storage.
Invalid freshness metadata and unknown Cache-Control extensions also prevent storage.
Max-age, s-maxage, Expires, Age, and Date can shorten the configured lifetime.
Visitor routes that enforce `no-store` remain uncached. Explicit aggregate configuration does not override that directive.
Request cache directives and conditional requests bypass the cache. Browser responses remain `Cache-Control: no-store`.
These checks use conservative [HTTP freshness rules](https://www.rfc-editor.org/rfc/rfc9111.html).

Each host retains at most 128 entries and 32 MiB of accounted cached data.
Entries include composed output, resolved requests, and child responses for policy replay.
Expired entries are removed during access or insertion. Capacity eviction prefers the earliest expiry and then oldest insertion.
Active requests retain their existing admission and byte limits. Custom composers can cache their buffered output.

Entry points: [cache storage](AggregateResponseCache.cs), [graph handler](AggregationGraphHandler.cs), and
[internal response policy](../Wafish.Runtime/InternalExecution/InternalResponseCachePolicy.cs).
Verify with the `aggregate-cache` regression group.
