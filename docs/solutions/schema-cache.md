# Concurrent first reads can register a schema twice

The schema tests sometimes failed with “Overwriting registered schemas is not permitted.” A schema parsed successfully in one test could fail when the full suite first loaded it from two threads. Both threads could enter the value factory of `ConcurrentDictionary.GetOrAdd` before either returned a value. Parsing registers the schema ID in process-wide state.

Cache a `Lazy<JsonSchema>` and evaluate only the entry returned by the dictionary. The losing factories create unused lazy values without touching the registry. Keep duplicate registration errors enabled.

Run `OutputSchemaTests.Parallel_readers_share_one_registered_inventory_schema` alone in a fresh process to exercise first use. It starts 32 readers, checks that every reader got the same instance and verifies that the schema still rejects an empty report. A full suite can warm the cache before this test runs.
