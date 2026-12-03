---
status: draft
review: pending
environment: null
depth: deep
supersedes: null
---

# Hardening for production quality: the Tier L record

## Goal

The branch `hardening/production-quality` hardens readers, rules, diff, inventory, dlp, the flow simulator, the CLI and the deploy gate in waves A to N. Most of it is Tier S or M. This record names the edits that touch protected paths (AGENTS.md, Change tiers), the decision behind each, and how each is checked, so the owner can review them before the `tier-L` label.

Done when the owner has read this record and the diff of the paths below, signed it off, and applied the `tier-L` label to the pull request. Until then its status stays `draft`; no agent signs it off.

### Won't build

- No change to `.github/`, `CODEOWNERS`, `AGENTS.md`, `bench/`, the kept roles (`skills/powerops-verify/`, `skills/powerops-review-security/`) or their plugin copies, `RoleEvalTests.cs`, `PluginManifestTests.cs` or `docs/examples/ephemeral-*`.
- No new route for the unrouted `pac` writes that `docs/HANDOFF.md` lists (`pac solution online-version`, `pac connection create` and `delete`, `pac catalog submit`, `pac admin delete` and `reset`); the deny rules stay their control.
- No change to `analyze.schema.json`: the unmatched-baseline count of wave F goes to stderr only.

## Protected paths changed

| Path | Wave and commit | Change |
|---|---|---|
| `docs/schemas/diff.schema.json`, `docs/schemas/README.md` | A, `4c61411` | `diff` `schemaVersion` 4 to 5: canonicalizer 2 sorts an app module's components before hashing (`canonicalizerVersion` 2), and the `uncompared` kind `componentFamily`. Nothing removed or renamed. |
| `docs/schemas/inventory.schema.json`, `docs/schemas/README.md` | C1-C3, `3426e32` | `inventory` `schemaVersion` 2 to 3: the licence driver id `code-app`. Nothing removed or renamed. |
| `src/PowerOps.Core/Output/SafeWrite.cs` | C6, `cae0839` | `/dev/stdout` and `/dev/stderr` are written through the process's own descriptor, not a new open of `/proc/self/fd/N`, which truncated a file stdout was redirected to. |
| `src/PowerOps.Core/Deploy/ImportCall.cs` | `26767da` | The msagent route of ECO-0023 (`agent deploy`, `agent package upload`), ported to this branch. |
| `src/PowerOps.Core/Deploy/ImportCall.cs` | C5, `f24de45` | Markers read as the shell joins words (quotes, backslashes, brace groups); wrappers (`sh -c`, `xargs`, `sudo`, `pwsh -c` ...) that name pac or hold a marker are unreadable; an allowed call must be the whole command; routes for `pac plugin push`, `data import`, `solution delete`, `solution publish`, `connector create`, `DeleteAndPromote` and `powerops plan sign-off`. |
| `src/PowerOps.Core/Deploy/ImportCall.cs` | F, `3130d9b` | Markers are also read percent-decoded twice (`Import%53olution`, `Delete%2541ndPromote`); the pac write words count only in text that names `pac` and `plan sign-off` only in text that names `powerops`, each needing a real gap, so `docker plugin push`, `sf data import` and `dotnet ef migrations add DataImport` pass; the Web API actions `UninstallSolution`, `PublishAllXml` and `PublishXml` route like `pac solution delete` and `publish`. |
| `src/PowerOps.Core/Deploy/ImportCall.cs` | G, `b79b57d` | The pac write words and `plan sign-off` count per command segment: only in a segment that names `pac` (or `Microsoft.PowerApps.CLI` or `Microsoft.PowerApps.CLI.Tool`, which `dnx` runs as pac) or `powerops`, or whose command word the shell builds (`$CMD`, `${P}c`, after `$(...)`); in every segment once the command defines a function (`f()`) or an alias; in PowerShell, in a command that names pac or powerops or holds a variable or subexpression. |
| `src/PowerOps.Core/Deploy/ImportCall.cs` | J, `331be55` | `defines` skips leading `Assignment` words before matching `alias`/`function` and blocks with dynamic commands when a write subcommand appears; `SegmentMarked` blocks when any non-literal word sits at or before a write subcommand (keeping trailing literal-command args like `docker plugin push "$TAG"` open); `eval`/`sh -c` wrappers block when a write subcommand pairs with `$` or backticks even inside single quotes. |
| `src/PowerOps.Core/Deploy/ImportCall.cs` | L, `3ac68a3` | `EvalWrappers` (with `watch`) and `$`/backtick checks scope to the wrapper's own segment while catching any word position in the segment (e.g. after `then`, `!`, `for`, `builtin`, `setsid`, `command`, `sudo`, `env`, `nohup`, `xargs`, `time`); `built` also skips shell keywords/wrappers and pairs with write words across segments (`$P $A`); literal non-wrapper programs allow plain `$VAR` flag args (e.g. `sf --target-org "$ORG" data import tree`). |
| `src/PowerOps.Core/Deploy/ImportCall.cs` | M, `306425a` | `CommandPrefixes` adds `if`, `while`, `until`; flag-argument `$VAR` allowance is restricted to literal `sf`, `docker`, `git`, and `gh` calls (so unlisted launchers like `strace`/`flock`/`dotnet` take the strict branch); `RunsEvalWrapper` checks command/wrapper-chain position only (so pathspecs like `git log -- scripts/bash` pass), and piped or dynamic-arg eval wrappers block across segments when paired with `$`/backticks and a write word. |
| `src/PowerOps.Core/Deploy/ImportCall.cs` | N | Unwinds wrapper options (`env`, `sudo`, `command`, ...) to the launched program; exempts bare `[`/`[[` test builtins from `built`; checks literal `-c` script operands separately from positional args (`sh -c 'true' "$FILE"`); detects any lone unquoted pipe anywhere earlier (`HasLonePipeBefore` covering newlines/comments/subshells); restricts `SafeWriteClis` `$VAR` allowance strictly to option values right after literal `-flag` (excluding `git -c`) and requires single-word write phrases for `git`/`gh`. |

## Waves G to N

- **G** (`b79b57d`): the gate scoping above; `PlanChecker`, the flow simulator and expression functions, the MCP server and SARIF output.
- **H** (`7a43333`): connector resolution in inventory, `dlp`, flow definitions and canvas source, and the rules PO007, PO034, PO036 and PO037. No protected path.
- **I** (`e54181a`): `diff` compares two `Both` folders in the managed flavour also when only one holds `_managed.xml` files, and gives an added or removed table a `(managed variant)` row when its managed forms or views differ; reports a canvas app whose package neither version holds; ignores a form `label` description that a managed export empties (unmanaged against managed only); and marks an uncompared item that both versions hold `(content differs)` from a digest read within the diff budget. The fixture pairs `both-pair/` and `flavour-pair/`, `CorpusBudgetTests` (the pinned findings per rule and `dlp` verdicts over `tests/fixtures`), a per-section option check in `DocsDriftTests`, and the docs. No protected path; the `diff` JSON shape and `schemaVersion` stay as they are.
- **J** (`331be55`) & **K** (`bbd310d`): `ImportCall` dynamic-prefix/wrapper/alias hardening (protected path above); `SolutionDiff` effective managed flavour on `Both`-vs-`managed` and directional managed-side blank label equivalence; `StructuralReader.HashStream` strict budget bounding + text CRLF normalization; `FlowSimulator` top-level-only `InitializeVariable`; `SarifReport` always-valid `region.startLine` (`1` on `.zip` and non-flow, exact line on unpacked flows); `McpCommand` `-32600` clarity; `InventoryReport`/`DlpEvaluator`/`PO037`/`PO040`/`PO042` unified connector resolution (exact key precedence + ref-only `Request` `ApiConnection`); `PO007` tenant-specific Entra authorities & UPN paths; `PO037` title qualification.
- **L** (`3ac68a3`): `FlowDefinition` envelope validation enforced by `DlpEvaluator`; `InventoryReport.ResolveHostConnector` ordinal-first key lookup and unambiguous case-insensitive fallback; `FlowSimulator.Blocks` strict validation of `else`, `default`, `cases`, and each case holder; `StructuralReader.HashStream` + `SolutionParser`/`YamlReader` zero-overread shared budget bound; `PO007` public Entra `/error`, Graph OData `@` annotation exemption, and embedded tenant host rejection; `ImportCall` segment-scoped eval wrapper + cross-segment `built` + literal flag-arg handling (protected path above).
- **M** (`306425a`): `FlowDefinition` recursive validation of nested `actions`/`else`/`default`/`cases`/action/case containers and `"properties": null`/`[]`; `InventoryReport` & `DlpCommand` consistent exit `3` (redacted stderr) on invalid flow envelopes; `FlowSimulator` rejects duplicate/missing static `Switch` `case` values as `Unsupported`; `PO007` flags Graph `/domains/<domain>` paths and OData `$filter` `@contoso.com` strings while keeping `@odata.*`/`@microsoft.graph.*` quiet; `ImportCall` closes `if`/`while`/`until`, unlisted launchers, and cross-segment piped/dynamic eval wrappers (protected path above).
- **N**: `FlowDefinition` flags missing/empty action `type` and `Scope` missing `actions`; `InventoryReport` & `DlpEvaluator` consistently prefix `<solution>:` on `EnvelopeError` diagnostics; `FlowSimulator` rejects dynamic `Switch` `case` expressions/interpolations and `Scope` missing `actions` as `Unsupported`; `PO007` scopes Graph/OData annotation exemptions strictly to single-segment annotations inside `$select`/`$expand` query values; `ImportCall` hardens wrapper option unwinding, bare `[`/`[[`, `-c` operand vs positional args, lone pipes across newlines/subshells/comments, and option-value/single-word checks on `sf`/`docker`/`git`/`gh` (protected path above).

## Decisions

1. **Schema versions move, nothing is removed.** Each bump adds a value or a kind and keeps every field and type, as `docs/schemas/README.md#versioning` asks; `OutputSchemaTests` validates every golden against its schema.
2. **SafeWrite keeps its one rule.** The refusal of links and inputs and the temp-file replace are unchanged; only the typed names `/dev/stdout` and `/dev/stderr` on Unix change how they are written. `WriteSitesTests` still holds every write to `SafeWrite`.
3. **The gate stays fail-closed where it can't read, and its narrowed markers can miss.** Every change to `ImportCall.cs` either adds a route or a marker form, or narrows a marker that blocked calls that run neither `pac` nor `powerops`. A pac write word or `plan sign-off` counts: in any command segment that names `pac`, `Microsoft.PowerApps.CLI` or `Microsoft.PowerApps.CLI.Tool` (the package `dnx` runs as pac), or `powerops`; in a segment holding a dynamic word inside the write subcommand or before it (`$CMD`, `${P}c`, after `$(...)`, `env $P ...`, `if $P ...`, `if true; then $P ...`, `strace $P ...`; excluding plain `$VAR` option values right after a literal flag on `sf`, `docker`, `git` excluding `-c`, or `gh`, with `git`/`gh` also requiring the write phrase inside one word); in a segment invoking an eval wrapper (`sh`, `bash`, `eval`, `watch`, ...) in command/wrapper position with `$` or backticks; and across segments when the command defines a function or alias with `pac`/dynamic words, runs a built command word (`$P $A`), or passes a lone pipe (including across newlines, comments, or subshells) or a non-literal/dynamic `-c` script to an eval wrapper while `$`/backticks and a write word appear anywhere in the command (`sh script.sh` on a file written earlier, `docker run --entrypoint "$P" ...`, and literal `-c 'true' "$FILE"` positional args stay open). A wrapper (`sh -c`, `xargs`, `sudo` ...) that names either program anywhere still blocks. These checks are heuristics, not a shell parser: a segment that runs pac through a name the gate can't see (a symlink or a script named otherwise, a `PATH` entry, a function or alias defined in an earlier command) and holds only a narrowed write word passes. The deny rules in `docs/HANDOFF.md` stay the first control.
4. **A mention still blocks.** A commit message that holds both `powerops` and `plan sign-off` is read as unreadable, as before wave F: telling a mention from a call would need a shell parser the gate doesn't have.

## Verification

- `tests/PowerOps.Core.Tests/Deploy/ImportCallTests.cs` and `tests/PowerOps.Cli.Tests/DeployGateCommandTests.cs`: each route and marker form blocks with exit `2`, and the generic phrases above exit `0`.
- `tests/PowerOps.Cli.Tests/OutputSchemaTests.cs` for the schemas, `tests/PowerOps.Core.Tests/Output/WriteSitesTests.cs` and the SafeWrite tests for the write path.
- `dotnet build --no-incremental -warnaserror`, `dotnet test` and `dotnet format --verify-no-changes` on the branch head.
- The `protected-paths` check lists exactly the paths of the table above.

## Risks

- A new spelling of an import that neither names `pac` nor holds a marker passes the gate, as before, and so does a narrowed write word in a segment that runs pac under a name the gate can't see (decision 3); `docs/HANDOFF.md` says the deny rules come first.
- A consumer pinned to `diff` version 4 or `inventory` version 2 must take the new schema or keep an older copy.
