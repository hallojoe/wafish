# Aggregation plugin

Follow the root instructions and `wafish-plugin-development` skill.
Preserve independent GET-only children in schema 1. Schema 2 can resolve bounded dependent requests.
Bind children to stable route identities. Authorize every resolved child before forwarding it.
Schema 1 preflights all children before any forwarding. Preserve snapshot and runtime ownership until children stop.
Bound concurrency, response buffers, and deadlines. Cancel and join siblings after failures.
Schema 1 never returns partial data. Schema 2 requires explicit partial-result configuration.
Never expose backend error bodies.
Run the aggregation and internal-routes regression groups, package checks, and both full regression suites.
Maintain at least 80% coverage of changed executable code.
Update README examples and source references when behavior changes.
