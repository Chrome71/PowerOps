# Decisions: m127-structural-diff

## Authority

- Asked to approve the recommended option of every decision this plan raised (repo-wide 1 to 3, R4, D1 to D7), the owner picked "Approve recommended" (2026-11-30, in the question picker). Each chosen option is spelled out under Choices.
- That answer approves the decisions, not the plan text: the owner still signs this plan's text by its body hash (Step 3) before any PowerOps code is written. No push and no pull request are approved.
- The milestone number is M127: M126 is already taken (`maintainers/plans/m125-doctor-front-door/plan.md:41`), and no plan, branch or build-plan entry uses M127 at 1f71243.

## Choices

### Repo-wide 1. Worktree: (a)

One linked PowerOps worktree and branch for this plan, made from 1f71243. Local commits only: no push and no pull request until the owner approves each one separately. The owner approved the worktree's writes into the repository's `.git` (refs, objects, worktree metadata); the `main` checkout is not changed.

### Repo-wide 2. Tier L: (a)

Accepted. The `tier-L` label is applied only by the owner, and only at a later pull request the owner authorizes; the `protected-paths` check runs then.

### Repo-wide 3 (D7). Plan location: (a)

`maintainers/plans/<number>-<name>/`, beside the other milestone plans: this folder, `maintainers/plans/m127-structural-diff/`, on branch `m127-structural-diff`.

### R4. References to private projects: (a)

The in-repo plan states its goal in PowerOps's own terms and names no private downstream project, its step or finding ids, or its file paths. A downstream consumer appears only as "any downstream consumer pinning the `diff` schema" (plan Done 9, Step 10).

### D1. Kept roles: (a), with the explicit yes for the loosened test

`powerops-verify` and `powerops-review-security` and their plugin copies stay byte-for-byte, and `DeployReviews.NotComparedByDiff` is removed (plan Data row 6). The owner gave the explicit yes D1 asked for: the test `DocsDriftTests.What_diff_does_not_compare_is_named_alike_in_the_verify_skill_the_diff_docs_and_the_deploy_note` is loosened. Its two removed assertions, at 1f71243:

- `tests/PowerOps.Cli.Tests/DocsDriftTests.cs:421`: `Assert.Equal(6, parts.Count);` (the count of six parts).
- `tests/PowerOps.Cli.Tests/DocsDriftTests.cs:423`: `Assert.Contains(phrase, diff, StringComparison.Ordinal);` (that the `diff` section of `docs/COMMANDS.md` holds the phrase).

The assertion at `:422`, that the verify role holds its sentence, is kept with the phrase written as a literal. Reason: plan Data row 6; the kept assertion is already enforced by the kept-role blob pins in `RoleEvalTests` (AGENTS.md:42). Accepted consequence: until a later milestone updates them, the two shipped kept roles say that `diff` does not compare security roles, tables, columns, forms, views or app modules (`skills/powerops-verify/SKILL.md:49`, `skills/powerops-review-security/SKILL.md:50`). That is false after this milestone, on the safe side: the roles then fall back to the stricter file-level `manifest` comparison.

### D2. Scope of `notCompared`: (a)

`notCompared` also lists, per layout, every folder and (XML layout) non-empty `customizations.xml` top-level element that the reader of the layout at hand does not read (plan Data row 4). Accepted consequence: any solution holding such a part (global choices, web resources, plug-ins; in the YAML layout also agents, app modules and roles) gives `complete: false`, which a consumer that treats `notCompared` as incomplete evidence can never accept as a pass.

### D3. Exit code with `notCompared` lines: (a)

Exit codes stay as documented (`docs/COMMANDS.md:244-246`): `0` no differences in what was compared, `1` differences. The JSON gains `complete` and the summary says `no changes in the parts compared; <n> not compared`. A consumer reads `complete` from the JSON. Not chosen, (b) exit `1`: a consumer that stops at a non-zero exit before reading the JSON would label such a result failed rather than incomplete.

### D4. `diff` `schemaVersion`: (a)

`diff` moves to `schemaVersion` 4, as the versioning rule requires when a closed enum grows (`docs/schemas/README.md:31`). Any downstream consumer pinning the `diff` schema moves to 4 in Step 10, not before.

### D5. The `plan status` fix: (a), a scope addition

The `signOff` field and text marker of `plan status` (plan Data row 8) were not part of this milestone's original scope, the structural `diff`; the owner approved them as a scope addition inside this milestone. Reasons: this milestone lands first and is already Tier L through `docs/schemas/`; Step 10's downstream contract check asserts `signOff` `valid` after sign-off and `changed` after a body edit, which only the fixed build passes; and the next maintainer plan's sign-off is then checked by the fixed tool. Not chosen: (b) a separate small milestone, also Tier L; (c) leaving it out.

### D6. YAML roles and app modules: (a)

Listed in `notCompared` until a sample of their YAML shape exists; a YAML solution holding them gives `complete: false`. Prerequisite P3 is therefore not needed.

### Approval for review (2026-11-30)

The owner's words, in the question picker: "approved for review; I sign after the review". It is a standing answer for M127: after Fable approves the corrected plan, the header is set to `status: approved` under it (Step 2) and `powerops-review-plan` runs. It is not the sign-off, which stays the owner's (Step 3).

### Name of the new `plan status` field

The owner's answer: "Keep signOff" (2026-11-30). The field is `signOff`; `signedOff` keeps its meaning, the header's date (plan Data row 8).

### C1. A malformed relationship, role or app-module file stays exit 3

From the hand-run checklist review of the draft (R4). Options: (a) make these reads optional, so a malformed file becomes an `Unread` entry; (b) keep today's behaviour, `InvalidDataException` and exit 3, which is unreadable, never equal. Chosen (b), the smaller blast radius: `analyze` reads these files eagerly (`SolutionParser.cs:114-143`; `LoadRoot`/`LoadXml` throw at `:879-887`), rules PO033 and PO034 read roles, and (a) would change `analyze` and those rules, which this milestone keeps unchanged. Only the files read for `diff` alone (table, form, view, ribbon) become `Unread` entries (plan Data row 4, Step 5).

### C2. A read-budget overrun in a read only `diff` makes is a `notCompared` line, not exit 3

From the same review (R5). Options: (a) the overrun becomes the line `structure: not read: the solution exceeds the read budget`, the table, column, form and view kinds are not compared for either side, `complete` is false, and the exit code stays 0 or 1; (b) exit 3, as any budget overrun is today. Chosen (a), by the building session within D3 (a), the owner's choice to keep `diff`'s exit codes: under (b), a solution that the GitHub Action diffed before could now exit 3, which `action/diff.sh:40-41` reports as "could not run" in the pull request comment. The reads still stop at the budget, so the guard against oversized input holds. A budget overrun in a read that `analyze` also makes stays exit 3, as today. Confirmed by the owner: "Report incomplete (Recommended)" (2026-11-30, in the question picker).

### Form labels in managed exports are not normalized

The managed and unmanaged exports of `ColumnLevelSecuritySampleSolution` differ only in the label `description` attributes of their three forms (plan A3). The owner's answer: "Keep as planned (Recommended)" (2026-11-30, in the question picker). No label normalization: a form is compared by its whole canonical `systemform` element, so Step 6's real-pair test expects `definition changed` for those three forms and nothing else. Consequence: the deploy review note, which compares an unmanaged folder with a managed zip, may show `definition changed` for forms whose only difference is a label the managed export blanks; the note is evidence, not a gate. Not chosen: a canonical rule that ignores form label descriptions, which would hide a real label change and add scope.

## Known limitation

- `powerops plan status` given a plan folder outside `docs/plans/` checks nothing: it prints `no plans found` and exits 0 (P4). The owner's answer: "Later milestone" (2026-11-30); not in M127's scope. M127 always passes `plan.md` to `plan status` (plan A4).

## Prerequisites (Step 1, 2026-11-30)

- P1. Met. Linked worktree `PowerOps-m127`, beside the main checkout, on branch `m127-structural-diff`, at 1f712433d15401489f8b827ccd17a9071babf193, made with `git worktree add <path> -b m127-structural-diff 1f71243`. The main checkout's HEAD, `git status` and refs other than the new branch are unchanged.
- P2. Met, by listing only: nothing was built or restored. `dotnet --list-sdks` lists 10.0.114, which `global.json` (10.0.100, `rollForward: latestFeature`) selects. The lock files (`src/PowerOps.Cli/packages.lock.json`, `src/PowerOps.Core/packages.lock.json`) name six packages: ModelContextProtocol.Core 2.4.0, System.CommandLine 3.0.0, Microsoft.Extensions.AI.Abstractions 10.11.0, Microsoft.Extensions.DependencyInjection.Abstractions 10.0.14, Microsoft.Extensions.Logging.Abstractions 10.0.14 and YamlDotNet 18.1.0. Each is in the local NuGet cache, with the content hash in its `.nupkg.metadata` equal to the lock file's. The test projects have no lock file: their direct packages, JsonSchema.Net 8.0.5 and xunit.v3 4.0.3, are in the cache, and so are all 49 packages of the main checkout's last test restore (2026-11-25, same direct versions). Step 10's `dotnet test` relies on that cache; a package missing then blocks, it doesn't pass.
- P3. Not needed: D6 (a).
- P4. Met, with a finding. `powerops plan status` from an offline build of 1f71243, run in the worktree:
  - Given the folder, `maintainers/plans/m127-structural-diff`, it prints `no plans found under maintainers/plans/m127-structural-diff` and exits 0: a folder outside `docs/plans/` is read as a repository root (`PlanChecker.Discover`). That output is not a check.
  - Given the file, `maintainers/plans/m127-structural-diff/plan.md`, it prints `maintainers/plans/m127-structural-diff: draft, review pending, 0 open questions, 0 admin questions` and `1 plan, 0 violations, 0 warnings`, exit 0. The plan is a draft, so it is not signed off, as expected.
  - D7 (a) stands. Plan A4, P4, Done 9 and Step 3 now name `plan.md` for every `plan status` run; `plan sign-off` takes the folder or the file (`PlanChecker.ResolvePlanFile`).

## Log

- 2026-11-30: plan written from the reviewed draft with the owner's answers above moved here; the draft's open questions removed from the plan; scope unchanged except the D5 addition, which the draft already held. `plan status` on `plan.md`: 0 violations, 0 warnings.
- 2026-11-30: Fable plan review round 1 REJECTED (4 findings), all answered in the plan text, no change of scope. F1: `powerops-review-plan` stops unless `status: approved`, so Step 2 sets `status: approved` (approved for review, logged here with the owner's words; not the sign-off) after the Fable approval and before that review, and Step 3 starts at `powerops plan sign-off`; the header stays `status: draft`. F2: the Data row 7 fixtures, `tests/fixtures/NOTICE.md`, the `analyze-fixtures.*` goldens and a `FixtureTests` load test move into Step 6, whose Done adds "`dotnet test` passes at this commit"; Steps 7 and 9 no longer name them. F3: Data row 8 and Step 4 say that `signedOff` (the header's date) keeps its meaning and says nothing about validity, and the `changed` test asserts the date is still present; the new field stays `signOff` for now. F4: Step 10's path check reads "the protected paths among the files `git diff --name-only 1f71243..HEAD` lists are exactly the four named under Tier and governance". New body hash a96012dfda8a475bedbb2a67e12f8506d1aaf2bc4143c982b8bd838c479e8460; `plan status` on `plan.md`: 0 violations, and one warning that `review.md` was written for an earlier version of the plan.
- 2026-11-30: the owner's answers recorded above: "approved for review; I sign after the review" (standing for M127; the header stays `status: draft` until Fable re-reviews the corrected plan), "Later milestone" for the `plan status` folder limitation, "Keep signOff" for the field name.
- 2026-11-30: `powerops-review-plan` checklist run by hand on the draft, in a fresh context (plan-hash ecd854f4…, 1 High, 5 Medium, 8 Low). Its `review.md` was moved out of this folder and is not committed; the formal review reruns after Fable approves. Each finding was checked against the code and fixtures. R1 (High, exported zips keep columns, forms, views and ribbons inline in `customizations.xml` `Entities/Entity`): confirmed in `tests/fixtures/zips/ColumnLevelSecuritySampleSolution.zip`, which holds no `Entities/` files, and in `tests/Shared/SolutionZip.cs`, which keeps `Entities/` paths. Data row 1 gains the export sources, Row 3 the same canonical unit in both XML layouts, Step 5 an export-shaped zip helper and the real-zip read test, Step 6 the folder-against-managed-export test and the real unmanaged-against-managed test. Checked: that real pair differs only in the label `description` attributes of its three forms (A3), so Step 6 expects `definition changed` for those three forms and nothing else. R2: confirmed; Row 3 excludes columns, forms, views and ribbon from a table's digest and privileges from a role's, with a Step 6 test that a retyped column is reported once. R3: confirmed (`tests/fixtures/alm-makers/Other/FieldSecurityProfiles.xml`; the export's `FieldSecurityProfiles` element and `maskingrules/` folder); Row 4 lists per file or element, named by kind, with a Step 6 parity test of `complete`. R4: confirmed; C1. R5: confirmed (`action/diff.sh:40-41`); C2. R6: covered by F1 (Step 2 sets `status: approved` for review; the skill sets `review: done`). R7: covered by F3 and the owner's "Keep signOff". R8: Constraints reworded: names, keys and privilege levels may be printed, form, view, ribbon and role content may not. R9: confirmed, the canvas comparison parses without whitespace and removes namespace declarations but does not sort attributes (`SolutionDiff.cs:321-339`); Done 2 says so. R10: covered by F4. R11: confirmed (`DeployReviews.cs:146`, "diff could not read"); Row 6 splits the note's count into "parts not compared" and "could not read", with a Step 8 test. R12: covered by F2 (`FixtureTests` in Step 6); the malformed form file can stay in the fixture because only `diff` reads forms (Data row 2), and that test checks `analyze` loads it. R13: Step 10 records the number of downstream consumers found and each result, or "none". R14: no action.
- 2026-11-30: plan body after F1 to F4 and the answers to the checklist review above: sha256 7e945828b5f1a8582a85a03032e624ce5c9deb86e0ff1558e21417207643e7dc; `plan status` on `plan.md`: 0 violations, 0 warnings. It supersedes a96012df…, which held F1 to F4 only and was never reviewed.
- 2026-11-30: the owner's answers: C2 "Report incomplete (Recommended)", now confirmed; form labels "Keep as planned (Recommended)", recorded above. `plan.md` unchanged (body sha256 7e945828…).
