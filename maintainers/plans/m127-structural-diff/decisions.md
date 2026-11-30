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
