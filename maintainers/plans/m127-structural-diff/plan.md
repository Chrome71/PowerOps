---
status: draft
review: pending
environment: null
depth: deep
supersedes: null
---

# M127: structural `diff` of tables, columns, relationships, roles, forms, views and app modules

## Goal

An agent or CI job reading `diff --format json` needs to know which parts were compared. Today `diff` compares the solution header, root components, missing dependencies, connection references, environment variables, flows, canvas apps and agents (`src/PowerOps.Core/Diff/SolutionDiff.cs:54-125`). It does not compare security roles, tables, columns, forms, views or app modules (`docs/COMMANDS.md:256`), and its `notCompared` lists only agent parts (`SolutionDiff.cs:149-186`). So the most common change to a shared Core solution, a new column on a shared table, gets no deterministic before/after evidence. This milestone makes `diff` compare those components by stable identity, compare canonically where it has no semantic comparison, and list what it could not read, so unreadable data is never reported as unchanged. It also fixes `plan status`, which keeps reporting `signed-off` after the plan body changed (see Data row 8).

Done when:

1. `diff` reports added, removed and changed components of eight new kinds, keyed as Data row 1 says: `table`, `column`, `relationship`, `role`, `rolePrivilege`, `form`, `view`, `appModule`. A column's type and requiredness changes are named in its detail (`type: nvarchar → int`, `required: none → required`). A role privilege's level change is named (`level: Basic → Global`). Forms, views, relationships, a table's other settings and an app module's other parts are compared canonically (Data row 3) and reported as `definition changed`, never with their content.
2. Semantically irrelevant reordering is not a change: file order and file names, column order in a table, privilege order in a role, role-map, site-map and page order in an app module, attribute order and insignificant whitespace in XML, and namespace-declaration placement (as the canvas-app comparison already treats them, `SolutionDiff.cs:321-339`). A test reorders each of these on one side and gets `no changes`.
3. `notCompared` (Data row 4) names every part of these kinds that one side holds and the reader could not read, and every top-level folder or `customizations.xml` element that `diff` does not read at all (decision D2, `decisions.md`). A part that was not read is never reported as unchanged: the text and Markdown summary say `no changes in the parts compared; <n> not compared` instead of `no changes` when `notCompared` is not empty (`src/PowerOps.Core/Output/DiffReport.cs:116-119`), and the JSON carries `complete` (Data row 5).
4. Both layouts: the unpacked XML layout and exported zip (`SolutionParser`), and the Dataverse Git YAML layout (`YamlReader`) for the kinds whose YAML shape is in the repo (tables, columns, relationships, forms, views: `tests/fixtures/powerops-seed-yaml/v1/entities/`, `entityrelationships/`). YAML roles and app modules are listed in `notCompared` until their shape is known (decision D6).
5. `diff` JSON moves to `schemaVersion` 4 (the closed `component` enum gains values, `docs/schemas/README.md:31`), with `docs/schemas/diff.schema.json`, its versioning paragraph in `docs/schemas/README.md`, `JsonOutput.DiffSchemaVersion` (`src/PowerOps.Core/Output/JsonOutput.cs:8-9`) and the goldens updated. No other output's version moves.
6. The existing goldens keep their change lists: `diff-seed.*` and `diff-agents.*` show the same changes as at 1f71243 (seed v1 and v2 differ only in a connection reference and a flow; their tables, forms and views are byte-identical). Their `notCompared` stays empty for the seed, so a consumer that treats a seed-against-seed `diff` as complete with no changes still gets that result.
7. The deploy review note names only what `diff` still does not compare (Data row 6); the kept roles stay byte-for-byte (decision D1).
8. `plan status` JSON carries `signOff`, and its text line marks a sign-off that is not valid; `status` stays the header's word (Data row 8).
9. Checks pass (Step 10): `dotnet build` with 0 warnings, `dotnet test`, `dotnet format --verify-no-changes`, and `powerops plan status` on this plan's `plan.md` with no violation (A4). Any downstream consumer pinning the `diff` schema must move to version 4; its contract check against a build of this branch passes with no check skipped as blocked.

### Won't build

- No semantic comparison of form layout, view FetchXML, ribbon XML or business-rule XAML: they are compared canonically (changed or not), and the detail never shows their content.
- No new risk labels. A removed table, column, form, view, role or app module carries the existing `removed-component` label through `Keyed` (`SolutionDiff.cs:218-251`); whether a column-type change gets its own label is a later decision.
- No change to the kept roles (`skills/powerops-verify/`, `skills/powerops-review-security/`), their plugin copies, `RoleEvalTests.cs`, `tests/eval/`, `bench/` or `AGENTS.md`.
- No change to `deploy plan`'s deletion check, which compares tables and canvas apps by count (`docs/COMMANDS.md:656`), or to the deploy gate.
- No change to `drift`, `analyze` findings, the rule set or the MCP tool list (`McpCommandTests.ToolNames` unchanged; the `diff` MCP tool passes the new JSON through, `src/PowerOps.Cli/McpCommand.cs:213-218`).
- No change to what the plan body hash covers: the header stays outside it (`src/PowerOps.Core/Plans/PlanDocument.cs:57-58`).
- No NuGet package: an offline build uses only the packages the lock files name.

## Users

- A maker or reviewer who runs `diff` on two versions of a shared Core solution and needs to see a new, removed or retyped column.
- An agent or CI job that reads `diff --format json` and must treat any `notCompared` line as incomplete evidence, and the deploy review note in `deploy plan` (`src/PowerOps.Core/Deploy/DeployReviews.cs:121`).
- A plan owner, and an agent or CI job that reads `plan status` before it builds or deploys from a plan.

## Data

Row 1. New components, their identity and compared fields. Identity is never a file path (`SolutionDiff.cs:15`); keys match ignoring case, as `Keyed` does (`SolutionDiff.cs:229-231`).

| component | key | name | compared | XML source (seen in the repo) | YAML source (seen in the repo) |
|---|---|---|---|---|---|
| `table` | the entity `Name` | none | presence; other settings canonically (Data row 3), including its ribbon file | `Entities/<t>/Entity.xml` `entity Name` (`tests/fixtures/powerops-seed/v1/Entities/pops_WorkItem/Entity.xml:5`), `customizations.xml` `Entities/Entity` (`SolutionParser.cs:356-359`), `Entities/<t>/RibbonDiff.xml` | `entities/<t>/entity.yml` (`YamlReader.cs:167-168`), `entities/<t>/ribbondiffs/ribbondiff.yml` |
| `column` | `<table>.<LogicalName>` | none | `type` (`Type`), `required` (`RequiredLevel`); the rest canonically | `attribute` elements of `Entity.xml` (`Entity.xml:16-20`) | `entities/<t>/attributes/<c>.yml` keys `Type`, `LogicalName`, `RequiredLevel` (`.../attributes/pops_name.yml:3-6`) |
| `relationship` | the `EntityRelationship` `Name` | none | `type` (`EntityRelationshipType`), referencing and referenced table; the rest (cascades) canonically | `Other/Relationships/*.xml` (`SolutionParser.cs:138-143`, `Other/Relationships/Owner.xml:3-12`) | `entityrelationships/<r>/entityrelationship.yml` (`YamlReader.cs:164-165`) |
| `role` | the role `id` (normalized) | role `name` | name; the rest canonically | `Roles/*.xml`, `customizations.xml` `Roles` (`SolutionParser.cs:118-123`) | not read (D6) |
| `rolePrivilege` | `<role id>/<privilege name>` | role `name` | `level` attribute, `(none)` when absent | `RolePrivilege name level` (`tests/fixtures/equipment-checkout/Roles/Front desk.xml:5-6`) | not read (D6) |
| `form` | `formid` (normalized) | `<table> <folder>` (`main`, `quick`, `card`) | canonical form XML | `Entities/<t>/FormXml/<kind>/{id}.xml` `systemform/formid` (`.../FormXml/main/{...}.xml:3-4`) | `entities/<t>/formxml/<kind>/<id>/systemform.yml` |
| `view` | `savedqueryid` (normalized) | `<table>` and the view's name when the file holds one | canonical saved query (FetchXML, layout, `isdefault`, `querytype`) | `Entities/<t>/SavedQueries/{id}.xml` (`.../SavedQueries/{2a24...}.xml:3-19`) | `entities/<t>/savedqueries/<id>/savedquery.yml` |
| `appModule` | `UniqueName` | none | site maps, pages and role map as sets (`Solution.cs:101-105`); the rest canonically | `AppModules/<n>/AppModule.xml` (`SolutionParser.cs:114-117`) | not read (D6) |

Row 2. Model. `Solution` (`src/PowerOps.Core/Model/Solution.cs:6-61`) gains init-only lists with empty defaults, so no existing constructor call changes: `Tables` (name, file, settings digest, columns: logical name, type, required level, settings digest), `Relationships` (name, type, referencing, referenced, digest), `Forms` (id, table, kind, digest), `Views` (id, table, name, digest), and `Unread` (Data row 4). `Role` (`Solution.cs:107-108`) gains `PrivilegeLevels` (name to level, init-only, empty default) so rules PO033 and PO034, which read `Privileges`, don't change. `AppModule` gains a settings digest. The parser reads these through `ReadBudget` (AGENTS.md:86) and lazily, as the entity sets already are (`SolutionParser.cs:134-136`), so `analyze` does not pay for a read that only `diff` needs. A digest is the SHA-256 of the canonical text (Row 3), so the model holds no form or view text.

Row 3. Canonical structural comparison, used where no semantic comparison exists: parse with `SolutionParser.ParseXml(..., ignoreWhitespace: true)` as the canvas comparison does (`SolutionDiff.cs:327`), drop namespace declarations (`SolutionDiff.cs:332`), sort each element's attributes by name, keep child-element order (in form and view XML it is layout order, which is meaningful), and for a column remove the `Type` and `RequiredLevel` elements that are compared on their own. YAML files go through `YamlXml` into the same XML form the reader already builds (`YamlReader.cs:47-55`). A file that does not parse is not canonicalized: it becomes a `notCompared` line (Row 4), never an equal or unequal digest.

Row 4. `notCompared` lines (one sentence each, cleaned as today through `TextReport.WriteNotCompared`, `src/PowerOps.Core/Output/TextReport.cs:71-82`), in addition to the agent lines of `SolutionDiff.cs:149-186`:

- `table '<t>': columns not read: <reason>` when a table's file has no readable `attributes` (the hand-written `demo_Queue` fixture keeps only its name, `tests/fixtures/NOTICE.md:72`).
- `<kind> '<key>': not read in the <old|new> version: <reason>` for a form, view, relationship, role or app-module file that is present and does not parse.
- YAML layout: one line per folder of the solution's files that the YAML reader does not read, naming the folder and its file count. Today that reader builds no roles, app modules, agents, site maps or canvas-app metadata beyond the canvas app element (`YamlReader.cs:56-90`; `inventory` says the same for canvas apps, model-driven apps and agents, `src/PowerOps.Core/Output/InventoryReport.cs:52`), so a YAML solution holding any of them gets a line (D6), as does any other folder that reader skips.
- With D2 (a), per layout: one line per folder, and in the XML layout per non-empty `customizations.xml` top-level element, that the reader of the layout at hand does not read, with its file or element count, for example `WebResources: 12 files not read by diff`. A fixed list of non-component elements is ignored (`Languages`, which every export holds: `tests/fixtures/powerops-seed/v1/Other/Customizations.xml`), and a test fails when the seed fixtures (both layouts) give any line.

Row 5. JSON (`DiffReport.WriteJson`, `DiffReport.cs:41-51`, record `Doc` at `:152`): `schemaVersion` 4; the `component` enum (`diff.schema.json:20`) gains the eight values of Row 1; a new required boolean `complete`, true exactly when `notCompared` is empty; the `notCompared` description (`diff.schema.json:36`) drops "Kinds diff never compares ... are not listed" under D2 (a). The risk enum (`diff.schema.json:29`) is unchanged. `docs/schemas/README.md` gets a "`diff` from 3 to 4" paragraph in the form of its "2 to 3" paragraph (`docs/schemas/README.md:36`). Exit codes stay as documented (`docs/COMMANDS.md:244-246`) under D3 (a).

Row 6. Deploy review note. `DeployReviews.NotComparedByDiff` (`src/PowerOps.Core/Deploy/DeployReviews.cs:15`) lists six parts that `diff` will now compare; the note built at `DeployReviews.cs:121` would then be false. Under D1 (a) the constant is removed, and the note names `diff`'s actual `notCompared` count, which `Changes` already appends (`DeployReviews.cs:139-146`), plus "business-rule XAML compared by name only" (`docs/COMMANDS.md:225`). The same note tail is a constant in two test files (`tests/PowerOps.Core.Tests/Deploy/DeployReviewsTests.cs:273`, `tests/PowerOps.Cli.Tests/DeployReviewWarningTests.cs:10`) and is quoted in `docs/COMMANDS.md:715`; all three change with it. The test `DocsDriftTests.What_diff_does_not_compare_is_named_alike_in_the_verify_skill_the_diff_docs_and_the_deploy_note` (`tests/PowerOps.Cli.Tests/DocsDriftTests.cs:410-424`) holds three assertions. Two are removed: the count of six parts (`:421`) and that `docs/COMMANDS.md`'s `diff` section holds the phrase (`:423`). The one kept, that the verify role holds its sentence (`:422`, with the phrase now written as a literal because the constant is removed), adds nothing the kept-role blob pins in `RoleEvalTests` don't already enforce (AGENTS.md:42). This is a loosened test; the owner gave the explicit yes it needs under D1, recorded in `decisions.md` with this row as its reason.

Row 7. Fixtures, synthetic only. New hand-written pairs in `tests/fixtures/structure/` (XML layout, `v1/` and `v2/`) and `tests/fixtures/structure-yaml/` (YAML layout), publisher prefix `stx`, made-up names and ids of the form `00000000-0000-0000-0000-0000000000nn`, no export, no tenant value. Their element names follow shapes already in the repo (Row 1 sources); no bytes are copied from an export. Cases: one table added and one removed; a column added, removed, retyped, and made required; a one-to-many relationship added, one removed and one whose cascade changed; a role added and one removed; a privilege added, one removed and one whose level was raised; a form, a view and an app module each added, removed and changed, and the same three only reordered or re-indented; a form file that does not parse; a table file with no `attributes`; under D2 (a), an unread `WebResources/` folder. `tests/fixtures/NOTICE.md` gets one entry ("made for this project, hand-written, fake values only", AGENTS.md:99-103). Because `ReportTests` analyzes the whole fixtures folder, the `analyze-fixtures.*` goldens change (AGENTS.md:105); the plan expects no new finding there and the golden diff is read line by line (AGENTS.md:107-112).

Row 8. `plan status` sign-off truth. `PlanChecker.Check` returns the header's `status` word (`src/PowerOps.Core/Plans/PlanChecker.cs:184-186`) and reports a changed body only as a violation (`PlanChecker.cs:149-156`, `SignOffFault` at `:204-207`); the text line prints the same word (`src/PowerOps.Core/Plans/PlanStatusReport.cs:25`). A consumer that reads `status` alone therefore treats an edited plan as signed off, and has to recompute the body hash itself to know better. The fix is additive, so `plan-status` stays at `schemaVersion` 1 (`docs/schemas/README.md:29`): `PlanReport` (`PlanChecker.cs:9-24`) gains `SignOff`, one of `valid`, `none` (draft or approved), `changed` (the body hash differs from `signed-off-hash`), `without-tool`, `unread` (malformed or unreadable), from the existing `NoSignOff`/`SignOffFault` (`PlanChecker.cs:203-214`); the JSON (`PlanStatusReport.cs:63-74`) gains a required `signOff` with that closed enum in `docs/schemas/plan-status.schema.json` (`:15`, `:18`); the text line reads `signed-off (not valid: changed since sign-off)` when it is not valid. `status` keeps its meaning, the header's word, so no consumer that reads it breaks; a consumer that needs the truth reads `signOff`.

## Automation

None.

## Screens

None.

## Environments and route

Offline: no tenant call. Built and tested in a separate PowerOps worktree and branch made from 1f71243 after the owner's sign-off; local commits only, no push and no pull request until the owner separately authorizes them (AGENTS.md:49).

## Solution and publisher

None (a PowerOps maintainer milestone, not a Power Platform solution).

## Tier and governance

- Tier L (AGENTS.md:51-57): the change edits protected paths `docs/schemas/diff.schema.json`, `docs/schemas/plan-status.schema.json`, `docs/schemas/README.md` (all under `docs/schemas/`) and `src/PowerOps.Core/Deploy/DeployReviews.cs` (under `src/PowerOps.Core/Deploy/`), as listed in `.github/scripts/protected-paths.sh:142-150`. Why each is touched: the schemas because the JSON changes (Data rows 5 and 8) and AGENTS.md's command recipe requires the schema with the output (AGENTS.md:95); `DeployReviews.cs` because its constant would otherwise state something false (Data row 6).
- What Tier L requires: a full signed plan (this one, signed with `powerops plan sign-off`), a fresh review (`powerops-review-plan` in a fresh context plus the Fable plan review, as M125 did: m125 plan.md:115), and, when a pull request is later authorized, the `tier-L` label applied by the owner only; the `protected-paths` check fails without it (AGENTS.md:57). No pull request is opened under this plan.
- Not touched, so no kept-role procedure runs: the kept roles and their plugin copies, `RoleEvalTests.cs` and `PluginManifestTests.cs` (AGENTS.md:42, :57), `bench/`, `AGENTS.md`, `.github/`, `SafeWrite.cs`, the ephemeral examples.
- Ecosystem rule (AGENTS.md:60-66): this milestone describes no external service's behaviour beyond the export file shapes already in the repo, so no compatibility row changes. The YAML shapes of roles and app modules are the exception, held as prerequisite P3.

## Constraints

- Offline, read-only, no new dependency, no network.
- Fixtures synthetic only (Data row 7); no real-tenant export enters the repo.
- JSON changes follow `docs/schemas/README.md:27-32`: `diff` to 4 because a closed enum grows; `plan-status` stays at 1 because it only gains a field.
- `diff`'s existing exit codes and change lists for existing fixtures are unchanged (Done 6).
- Nothing a form, view, ribbon or role file holds is printed; details are field names and short values only, cut to 100 characters as today (`SolutionDiff.cs:204-216`), and `--show-values` redaction applies to the new details as to the old (`SolutionDiff.cs:117-122`).

## Assumptions

- A1. The XML and YAML shapes in Data row 1 are those of the fixtures named there; a file in another shape is a `notCompared` line, never a guess.
- A2. The role shape is the one in `tests/fixtures/equipment-checkout/Roles/Front desk.xml:2-6` (`Role id name`, `RolePrivileges/RolePrivilege name level`). Every privilege there has a `level`; a privilege without one compares as `(none)`, covered by a hand-written test case, not by a fixture.
- A3. `pac solution unpack` writes `AppModule_managed.xml` for a managed zip and both files for "Both" (`SolutionParser.cs:180-181`); forms and views of a managed zip may carry managed-only differences. The deploy review note compares an unmanaged folder with a managed zip (`DeployReviews.cs:139-146`), so it may show more `definition changed` items than before; the note is evidence, not a gate (`DeployReviews.cs:121`).
- A4. `powerops plan status` checks a plan outside `docs/plans/` only when given its `plan.md`: given this folder, it treats it as a repository root, finds no `docs/plans/`, prints `no plans found` and exits 0 (`PlanChecker.Discover`, `src/PowerOps.Core/Plans/PlanChecker.cs:69-72`). `plan sign-off` takes the folder or the file (`PlanChecker.ResolvePlanFile`). So every `plan status` run of this plan names `maintainers/plans/m127-structural-diff/plan.md`, and a `no plans found` line is a failed check, not a pass. Step 1 ran it with a build of 1f71243 (P4, `decisions.md`); Step 3 runs it again.

## Open questions

None. The owner's answers to R4 and D1 to D7 are in `decisions.md`.

## Prerequisites

- P1. A separate PowerOps worktree and branch authorized by the owner (`decisions.md`, repo-wide 1). It is a linked git worktree of the owner's repository, so it writes to that repository's `.git` (refs, objects, worktree metadata); the owner's `main` checkout is not changed.
- P2. Offline build inputs present: .NET SDK 10.0.114 and the NuGet packages the lock files name, in the local cache; no download. Missing ones block, they don't pass.
- P3. For D6 (b) only: a scrubbed YAML-layout sample of a role and an app module from the owner. Not needed: D6 (a) was chosen.
- P4. A run of `powerops plan status` on a plan outside `docs/plans/` (A4); if it fails, D7 falls back to (b).

## Questions for your admin

None.

## Steps

1. **Prerequisites** (main session). Confirm P1 to P4 (Prerequisites above); record in `decisions.md`. Done: each is met or named as a stop.
2. **Plan review** (main session). Fable plan review until approved; `powerops-review-plan` in a fresh context writes `review.md`; every finding answered in `decisions.md`. Done: both approve, no open High.
3. **Sign-off** (owner). Open questions answered and moved to `decisions.md`; `status: approved`; `powerops plan sign-off <plan folder>`, logged with the owner's words; `powerops plan status <plan folder>/plan.md` shows one plan and no violation (A4). Done: valid sign-off hash.
4. **`plan status` fix, test first** (opus). Files: `src/PowerOps.Core/Plans/PlanChecker.cs`, `PlanStatusReport.cs`, `docs/schemas/plan-status.schema.json`, `tests/PowerOps.Core.Tests/Plans/PlanCheckerTests.cs`, `PlanStatusReportTests.cs`, `tests/PowerOps.Cli.Tests/PlanCommandTests.cs`, `tests/golden/plan-status.json`, and `docs/COMMANDS.md`'s `plan and skills` section (`:1004`, where `plan status` "checks ... that a signed-off plan still matches its recorded hash": add the `signOff` field and the text marker). Tests: each of the five `signOff` values, including a body edited after sign-off giving `changed` with `status` still `signed-off`; the text line. Done: Done 8. Its own commit (`fix(plan):`).
5. **Model and readers, test first** (opus). Files: `src/PowerOps.Core/Model/Solution.cs`, `src/PowerOps.Core/Readers/SolutionParser.cs`, `YamlReader.cs`; tests in `tests/PowerOps.Core.Tests/Readers/`. Tests: each Row 1 source in both layouts, a zip of the same folder reads equal, a malformed file gives an `Unread` entry not an exception where the file is optional, budget limits hold, `analyze` output for every existing fixture unchanged. Done: Data row 2.
6. **Comparison, test first** (opus). Files: `src/PowerOps.Core/Diff/SolutionDiff.cs`; `tests/PowerOps.Core.Tests/Diff/SolutionDiffTests.cs`. Tests: every Row 7 case, each reorder case giving no change, each unreadable case giving its `notCompared` line, redaction of new details. Done: Done 1 to 4.
7. **Report, schema and goldens** (opus). Files: `src/PowerOps.Core/Output/DiffReport.cs`, `JsonOutput.cs`, `docs/schemas/diff.schema.json`, `docs/schemas/README.md`, `tests/PowerOps.Core.Tests/Output/DiffReportTests.cs`, `tests/PowerOps.Cli.Tests/DiffCommandTests.cs`, new goldens `diff-structure.{txt,json,md}`, updated `analyze-fixtures.*`; golden procedure of AGENTS.md:107-112. Done: Done 5 and 6; `OutputSchemaTests` validates the new goldens.
8. **Deploy note and docs test** (opus). Files: `src/PowerOps.Core/Deploy/DeployReviews.cs`, `tests/PowerOps.Core.Tests/Deploy/DeployReviewsTests.cs` (the note tail at `:273`), `tests/PowerOps.Cli.Tests/DeployReviewWarningTests.cs` (the same tail at `:10`), `tests/PowerOps.Cli.Tests/DocsDriftTests.cs` (`:410-424`). Done: Done 7; the two removed assertions are listed in `decisions.md`.
9. **Docs** (opus). Files: `docs/COMMANDS.md`: the `diff` section (What it does, Output, Exit codes, Limits: `:202-256`), the `manifest` sentence that names what `diff` doesn't compare (`:272`), and the `deploy plan` review-note text (`:715`, the note's wording; `:719`, what a note does not show); `tests/fixtures/NOTICE.md`, `maintainers/BUILD-PLAN.md` (milestone section, build-order item and decisions, numbers taken at commit). Done: `DocsDriftTests` pass; no line over 1,500 characters; `git grep -n "not compared by diff"` and `grep -n "security roles, tables" docs/COMMANDS.md` find no stale hit outside `maintainers/`, the kept roles and their plugin copies (at 1f71243 the hits are `docs/COMMANDS.md:256`, `:272`, `:715`, `DeployReviews.cs:121`, `DeployReviewWarningTests.cs:10`, `DeployReviewsTests.cs:273`, all in Steps 8 and 9).
10. **Checks, downstream schema move, work review** (main session). In the PowerOps worktree: `dotnet build` (0 warnings), `dotnet test`, `dotnet format --verify-no-changes`, `git diff --name-only <base>..HEAD` lists exactly the protected paths named under Tier and governance. Outside this repository, any downstream consumer pinning the `diff` schema must move to version 4: it pins this branch's local commit (reachable through the repository's own object store; nothing is pushed), moves its `diff` schema version to 4 and its list of what `diff` does not compare to what still is not compared, asserts `signOff` `valid` after sign-off and `changed` after a body edit (D5), and runs its contract check against that build. A check skipped as blocked is not a pass. Then Fable work review. Done: Done 9; `status: done` only after the owner accepts the work review.

## Risks

- Reading every table, form and view makes `diff` slower and can hit `ReadBudget` on large solutions, where it now exits 3 (unreadable) instead of succeeding; the lazy read keeps `analyze` unaffected (Data row 2).
- With D2 (a), many real solutions show `notCompared` lines (web resources, plug-ins, option sets), so a consumer that treats `notCompared` as incomplete evidence sees `complete: false` more often. That is the intended honesty; it may surprise.
- Managed-versus-unmanaged export differences can add `definition changed` items to the deploy review note (A3).
- Canonical comparison may report a change the platform treats as equal (for example a regenerated default attribute); it never hides a change, which is the safe direction.
- The YAML layout's roles and app modules stay unread until P3; a YAML solution holding them gives `complete: false`.
- The `DocsDriftTests` change (Data row 6) removes two of three assertions, a loosened test; the owner's explicit yes under D1 is recorded in `decisions.md`. Under D1 (a) the shipped kept roles state something false about `diff` until a later milestone.
- If a downstream consumer's offline build of this branch lacks SDK 10.0.114 or a locked package, its verification is blocked, not passed.

## What the owner signs

- This plan text, by its body hash, with R4 and D1 to D7 answered in `decisions.md`.
- Tier L, and that the `tier-L` label and `protected-paths` check happen only at a later, separately authorized pull request.
- One PowerOps worktree and branch from 1f71243 for this milestone (P1), local commits only, no push or pull request.
- The two removed assertions (Data row 6) and the `diff` `schemaVersion` 4 bump.
