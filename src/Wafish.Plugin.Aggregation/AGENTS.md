# Aggregation plugin

Follow the root instructions and `wafish-plugin-development` skill.
Preserve independent GET-only children in schema 1. Schema 2 can resolve bounded dependent requests, explicit writes, and completed-result NDJSON events.
Bind children to stable route identities. Authorize every resolved child before forwarding it.
Schema 1 preflights all children before any forwarding. Preserve snapshot and runtime ownership until children stop.
Bound concurrency, response buffers, and deadlines. Cancel and join siblings after failures.
Schema 1 never returns partial data. Schema 2 requires explicit partial-result configuration.
Never expose backend error bodies. Never retry uncertain writes or promise rollback.
Authorize write parents and children. Preserve applicable CSRF checks and report every child outcome.
After streaming starts, use terminal events for later failures. Bound output and observe backpressure.
Cache only complete buffered reads. Recheck child policies before cached output. Respect upstream privacy and freshness limits.
Run the aggregation, aggregate-graphs, aggregate-workflows, aggregate-cache, and internal-routes regression groups, package checks, and both full regression suites.
Maintain at least 80% coverage of changed executable code.
Update README examples and source references when behavior changes.
