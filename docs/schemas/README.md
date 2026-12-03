# JSON Schemas

JSON Schemas (draft 2020-12) for the JSON that `powerops` prints. Every output has an integer `schemaVersion` as its first root property.

| Schema | Emitted by |
|---|---|
| [analyze.schema.json](analyze.schema.json) | `powerops analyze --format json` |
| [deploy-apply.schema.json](deploy-apply.schema.json) | `powerops deploy apply --format json` |
| [deploy-plan.schema.json](deploy-plan.schema.json) | `powerops deploy plan --format json` and `--save` (the plan file) |
| [diff.schema.json](diff.schema.json) | `powerops diff --format json` |
| [dlp.schema.json](dlp.schema.json) | `powerops dlp --format json` |
| [doctor.schema.json](doctor.schema.json) | `powerops doctor --format json` |
| [drift.schema.json](drift.schema.json) | `powerops drift --format json` |
| [inventory.schema.json](inventory.schema.json) | `powerops inventory --format json` |
| [manifest.schema.json](manifest.schema.json) | `powerops manifest --format json` |
| [plan-status.schema.json](plan-status.schema.json) | `powerops plan status --json` |
| [plan-facts.schema.json](plan-facts.schema.json) | `powerops plan facts` (both the available and the unavailable shape) |
| [rules.schema.json](rules.schema.json) | `powerops rules --json` |
| [settings-apply.schema.json](settings-apply.schema.json) | `powerops settings apply --format json` |
| [settings-validate.schema.json](settings-validate.schema.json) | `powerops settings validate --format json` |
| [test.schema.json](test.schema.json) | `powerops test --format json` |
| [dlp-snapshot.schema.json](dlp-snapshot.schema.json) | the closed-schema data-policy snapshot file `powerops dlp --policies` reads (not an output, so its own `schemaVersion` moves independently of CLI outputs; `additionalProperties: false` rejects unknown properties, wrong types, or missing required fields with exit code 3) |
| [flow-test.schema.json](flow-test.schema.json) | the file format of the `*.flowtest.json` files `powerops test` reads (not an output, so no `schemaVersion`). It uses a closed schema (`additionalProperties: false`): the code rejects a property that is not listed, a wrong type and a missing required property, so a test file cannot silently ignore a typo |
| [snapshot.schema.json](snapshot.schema.json) | the snapshot files `powerops drift --save` writes (a file format with its own `schemaVersion`, which moves only when the file format changes, not with the outputs above) |
| [powerops-run.schema.json](powerops-run.schema.json) | Local benchmark and evaluation telemetry records (`powerops-run/1`) have their own `schemaVersion: 1`. The schema is closed (`additionalProperties: false`). Unavailable metrics use `null`, never `0`. |

The baseline file (`powerops-baseline.json`) is a file format with its own `version`, not an output. The settings file `powerops settings generate` writes is pac's deployment settings format, not an output, so it has no `schemaVersion`.

## Versioning

- Adding a field keeps `schemaVersion`. The CLI output schemas do not set `additionalProperties: false`, so a consumer built on the current schema still accepts output with new fields. Consumers should ignore fields they do not know.
- Removing or renaming a field, or changing its type or meaning, bumps `schemaVersion`.
- Adding a value to a closed list (an `enum` or `const`, such as `diff`'s `component` and `risks`) bumps `schemaVersion` too: a consumer that validates against the published schema rejects a value the schema doesn't list. This rule holds from `diff` 2 on; before it, the lists of `deploy plan`, `deploy apply` and `drift` gained values at version 1.
- Each output's version moves on its own. `diff` is at 6, `deploy plan` and `inventory` are at 3, and `drift` is at 2, and so is the snapshot file; every other output is at 1.

**`diff` from 1 to 2.** Version 2 added the components `agent` and `agentTool` and the risk labels `agent-tool` and `agent-instructions`. Nothing was removed or renamed, and every field keeps its type and meaning. A consumer that checks `schemaVersion` accepts 2, and one that validates the output takes the new `diff.schema.json`. The schema's `$id` points at `main`, so a consumer that fetches it there gets version 2 as soon as it merges; to stay on version 1 for a while, keep a copy of the schema from an earlier commit.

**`diff` from 2 to 3.** Version 3 added the risk label `same-version`. Nothing was removed or renamed, and every field keeps its type and meaning. A consumer that checks `schemaVersion` accepts 3, and one that validates the output takes the new `diff.schema.json`. The schema's `$id` points at `main`, so a consumer that fetches it there gets version 3 as soon as it merges; to stay on version 2 for a while, keep a copy of the schema from an earlier commit.

**`diff` from 3 to 4.** Version 4 added the eight structural `component` values (`table`, `column`, `relationship`, `role`, `rolePrivilege`, `form`, `view`, `appModule`), top-level `canonicalizerVersion`, `complete`, `unread` and `uncompared`, and per-change `mode`, `beforeDigest` and `afterDigest`. Nothing was removed or renamed, and `notCompared` keeps 1-to-1 count parity with `unread` and `uncompared`. Because `diff.schema.json` pins `"canonicalizerVersion": { "type": "integer", "const": 1 }`, under the `const` rule above any future canonicalizer change that alters digests and moves `canonicalizerVersion` from `1` to `2` also bumps `diff`'s `schemaVersion` so schema-validating and digest-comparing consumers move together. A consumer that checks `schemaVersion` accepts 4, and one that validates the output takes the new `diff.schema.json`. The schema's `$id` points at `main`, so a consumer that fetches it there gets version 4 as soon as it merges; to stay on version 3 for a while, keep a copy of the schema from an earlier commit.

**`diff` from 4 to 5.** Canonicalizer version 2 sorts the components in an app module's `AppModuleComponents` before hashing, so their order no longer changes an `appModule` digest, and `canonicalizerVersion` moves from `1` to `2`. The `uncompared` kind gained `componentFamily`: a component kind (`role`, `appModule` or `agent`) that one side's layout does not read, so the other side's items of that kind are not claimed as added or removed. Nothing was removed or renamed. A consumer that checks `schemaVersion` accepts 5, and one that compares digests across runs recomputes them, since canonicalizer 1 and 2 digests of an app module differ. The schema's `$id` points at `main`; to stay on version 4 for a while, keep a copy of the schema from an earlier commit.

**`diff` from 5 to 6.** Canonicalizer version 3 includes `Workflow.ModernFlowType` (distinguishing absent `(none)` from `0`, `1` and `2`) in workflow digests, so changing or adding a workflow's licensing type always changes `beforeDigest` and `afterDigest`, and `canonicalizerVersion` moves from `2` to `3`. Nothing was removed or renamed. A consumer that checks `schemaVersion` accepts 6, and one that compares workflow digests across runs recomputes them, since canonicalizer 2 and 3 digests of a workflow differ. The schema's `$id` points at `main`; to stay on version 5 for a while, keep a copy of the schema from an earlier commit.

**`deploy plan` from 1 to 2.** Version 2 added the item kind `agent`, which names each Copilot Studio agent of a zip the plan would import. Nothing was removed or renamed, and every field keeps its type and meaning. A consumer that checks `schemaVersion` accepts 2, and one that validates the output takes the new `deploy-plan.schema.json`. `deploy apply` reads only plan files of version 2, so a plan file made by an earlier version has to be made again. The schema's `$id` points at `main`, so a consumer that fetches it there gets version 2 as soon as it merges; to stay on version 1 for a while, keep a copy of the schema from an earlier commit.

**`deploy plan` from 2 to 3.** Version 3 added the item kind `stays`, which names each flow, environment variable or connection reference of the target's unmanaged solution that an unmanaged zip does not have. Nothing was removed or renamed, and every field keeps its type and meaning. A consumer that checks `schemaVersion` accepts 3, and one that validates the output takes the new `deploy-plan.schema.json`. `deploy apply` reads only plan files of version 3, so a plan file made by an earlier version has to be made again. The schema's `$id` points at `main`, so a consumer that fetches it there gets version 3 as soon as it merges; to stay on version 2 for a while, keep a copy of the schema from an earlier commit.

**`drift` from 1 to 2.** Version 2 added the item kinds `agent-missing` (drift) and `agent-published` (information), and the subjects of components of type 10000 and above can now read `<definition name> <schema name or id>` where both environments of a pair hold type names. Nothing was removed or renamed, and every field keeps its type and meaning. A consumer that checks `schemaVersion` accepts 2, and one that validates the output takes the new `drift.schema.json`. The schema's `$id` points at `main`, so a consumer that fetches it there gets version 2 as soon as it merges; to stay on version 1 for a while, keep a copy of the schema from an earlier commit.

**`inventory` from 1 to 2.** Version 2 added the licence driver ids `agent-flow` and `ai-builder-action` to `licenceDrivers[].id`. Nothing was removed or renamed, and every field keeps its type and meaning. A consumer that checks `schemaVersion` accepts 2, and one that validates the output takes the new `inventory.schema.json`. The schema's `$id` points at `main`, so a consumer that fetches it there gets version 2 as soon as it merges; to stay on version 1 for a while, keep a copy of the schema from an earlier commit.

**`inventory` from 2 to 3.** Version 3 added the licence driver id `code-app` to `licenceDrivers[].id`. `http-action` also fires on a `Request` trigger of kind `Http`, `custom-connector` on an undeclared connector id that reads as a custom connector's, `connectors` gains the connectors that only an action's or trigger's host names, `shared_uiflow` is listed under `notClassified` when a flow that is not a cloud flow calls it, and two connector ids that print alike after redaction get a ` (2)` suffix. Nothing was removed or renamed, and every field keeps its type. A consumer that checks `schemaVersion` accepts 3, and one that validates the output takes the new `inventory.schema.json`. The schema's `$id` points at `main`; to stay on version 2 for a while, keep a copy of the schema from an earlier commit.

**The snapshot file from 1 to 2.** Version 2 added `name` and `schemaName` on every component and the list `agents`, which hold the definition names of components of type 10000 and above and the schema names of the solution's agents and agent components. A version-1 file still loads (it has no names, so a pair with it is compared by type number and id, and the report says so). A version-2 file is refused by a powerops from before this change, which accepts version 1 only. A snapshot read without names (the solution is not installed, or a deploy target) is still written as version 1, byte for byte, so the digests and plan hashes of `deploy plan` do not move. The schema's `$id` points at `main`; a consumer that validates snapshot files takes the new `snapshot.schema.json`, which accepts both versions.

Tests validate golden output files in `tests/golden/` against these schemas, and fail for a golden `*.json` that has no schema.
