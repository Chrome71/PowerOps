# AGENTS.md

PowerOps is an open-source .NET 10 CLI toolkit for Microsoft Power Platform: analysis, diffing, testing and repeatable deployment. It works alongside `pac`. Plan and principles: [docs/FOUNDATION.md](docs/FOUNDATION.md).

## Layout

- `src/PowerOps.Cli/`: the `powerops` command-line tool
- `src/PowerOps.Core/`: the library under it: readers, rules, the simulator and the report builders
- `tests/PowerOps.Cli.Tests/`: xUnit tests of the commands
- `tests/PowerOps.Core.Tests/`: xUnit tests of the library
- `tests/Shared/`: helpers both test projects use (`Golden`, `SolutionZip`)
- `tests/eval/`: the set that measures agent roles: its cases, key, baseline and run script
- `tests/sketch-eval/`: the calibration of the sketch judge, `powerops-review-sketch`: its key of five rows, their plans and sketches, and how to run it. A change to the judge, the scale or a gate in `baseline.md` reruns the calibration on all five rows, and every row must keep the verdict its key expects
- `skills/`: the planning skills and the two report roles (`SKILL.md` files)
- `action/`: the scripts the composite GitHub Action (`action.yml`) runs
- `docs/`: user guides, command reference, rules, schemas and examples; install details are in `docs/INSTALL.md`
- `maintainers/`: historical milestone and phase plans (`maintainers/plans/`), `maintainers/BUILD-PLAN.md` and benchmark lineage provenance (`maintainers/lineages.md`)
- `plugins/`: the Claude Code and Codex plugins that `.claude-plugin/marketplace.json` and `.agents/plugins/marketplace.json` list. Their `skills/` folders are generated copies of `skills/`. The plugins ship no agents: the six Power Platform specialists stay in `.claude/agents/` for work on this repo (M121: after the M119 eval, the owner kept none)

## Commands

Requires the .NET 10 SDK (see `global.json`).

```sh
dotnet build
dotnet test
dotnet format --verify-no-changes   # what CI runs
dotnet format                       # fix formatting
dotnet pack src/PowerOps.Cli -c Release -o artifacts
```

## Rules

- Offline first: commands work on exported or unpacked solutions, with no tenant, wherever possible (the live reads of `drift` and of `doctor --live` are the exceptions).
- Read-only by default. Anything that writes to a tenant or to files outside the output path needs an explicit flag. The exceptions are the commands whose job is to write: `baseline` writes `powerops-baseline.json` in the current folder unless `--out` says otherwise, `plan sign-off` edits the plan it is given, and `skills install` writes the skill folders; besides, the review check of `deploy plan`, `deploy apply` and `deploy gate` has `pac` unpack a zip that a review names as its deploy-hash into a temp folder, which it deletes. Every other write goes through `SafeWrite` (Core): it refuses a symbolic link at the target and a file the command was given as an input, and replaces a file through a temp file.
- Never run `powerops deploy apply --apply`, or call the MCP tool `deploy_apply` with `apply: true`, unless the user said yes to that environment in this session: one yes per target environment per deployment (decision 67, amended by decision 74). An agent runs a local `deploy apply --apply` only with `--require-reviews`. An agent never runs `powerops settings apply --apply`: it checks no review, so it is the person's own command and no yes covers it. Ask in chat first; the tool's form, where the user types the environment's name, is where they confirm.
- Machine-readable output: stable JSON or SARIF (Markdown for PR comments), and meaningful exit codes.
- Call `pac` as a subprocess. Do not reimplement it. Pass arguments as a list, never through a shell string. The one exception is Windows, where `az` is `az.cmd`: `cmd.exe` parses its arguments, and .NET's quoting is no escape there. The only variable argument is the environment URL, which is checked against the documented Dataverse hosts when it is read, and its pattern (https, letters, digits, `.` and `-`) is checked again right before the `az` call. Reads that `pac` prints in no documented format go through the Dataverse Web API, with a token from `az` run the same way. The reads that parse `pac`'s text or JSON are these exceptions, each chosen in a plan, with where its format was observed:
  - `pac org who` (`plan facts`, `settings apply`, `doctor --live`, and `drift` and `deploy` for `--env` and `--target`): the `Friendly Name:`, `Org URL:` and `Environment ID:` lines (`doctor --live` and `plan facts` keep only `Friendly Name:`). Decision 15 in [maintainers/BUILD-PLAN.md](maintainers/BUILD-PLAN.md) keeps it so that `--env` takes what `pac` takes. The format was observed in `tests/fixtures/pac/org-who.txt` and `tests/fixtures/pac/drift/capture/`.
  - `pac solution list` (`plan facts`): the Unique Name, Version and Managed columns of its table, from the M3 design in [docs/PLANNING-SKILLS.md](docs/PLANNING-SKILLS.md) (BUILD-PLAN M3). No capture of it is kept; the samples in `tests/PowerOps.Cli.Tests/PlanFactsTests.cs` and `tests/PowerOps.Cli.Tests/McpCommandTests.cs` are the only record of the layout.
  - `pac power-automate list-cloud-flows --json` (`settings apply`): the `workflowId` and `stateCode` fields, chosen as Q4 of the [M7 live plan](maintainers/plans/m7-settings-live/decisions.md) because the command is preview with no documented fields. The format was observed in `tests/fixtures/pac/list-cloud-flows-*.json`.
- Skill text of a kept role (`powerops-verify`, `powerops-review-security`): a typo or formatting edit needs only a recorded comparison with the evaluated text, recorded as a log line of `maintainers/plans/m96-security-coverage/decisions.md` in the form ``- yyyy-MM-dd: comparison recorded: `<path>` is now blob `<id>` ...``; a test in `RoleEvalTests` holds both roles and `run.sh` to the pinned or recorded ids. That test catches an edit with no recorded comparison, not a false record: the person's review of each recorded comparison is the control. A change to a check, command, stop rule, input or report line reruns that pass on all its cases and both families, recomputes the keep rules and renews the person's decision before it ships. The evaluated text of both roles is pinned by git blob id in the Data section of `maintainers/plans/m96-security-coverage/plan.md`.
- Make the smallest change that fully solves the task. No unrequested features, options or dependencies.
- New logic comes with tests.
- Keep `dotnet format --verify-no-changes` clean.
- Use Conventional Commits (`feat`, `fix`, `docs`, `chore`, `refactor`, `test`, `ci`).
- Never commit secrets, tokens, tenant URLs or credentials. Use fake values in fixtures and examples.
- Do not edit the version in `Directory.Build.props`, `.release-please-manifest.json`, `plugins/claude/.claude-plugin/plugin.json`, `plugins/codex/.codex-plugin/plugin.json` or the changelog. Releases manage them.
- Never push, publish or open a pull request unless asked. Pull request titles are Conventional Commits too. For anything large, suggest opening an issue first.

## Change tiers

A change takes the highest tier any of its files reaches; the pull request template asks for it.

- **Tier S**: docs, tests, removals and typo fixes. A pull request and CI.
- **Tier M**: a bounded rule, reader, command or skill edit that touches no protected path. A short plan (at most 40 lines), a review and CI.
- **Tier L**: an add, edit, delete or rename of a protected path: `.github/`, `CODEOWNERS`, `AGENTS.md`, `bench/`, `docs/schemas/`, `src/PowerOps.Core/Deploy/`, `src/PowerOps.Core/Output/SafeWrite.cs`, the kept roles (`skills/powerops-verify/`, `skills/powerops-review-security/`), their plugin copies (`plugins/claude/skills/powerops-verify/`, `plugins/claude/skills/powerops-review-security/`, `plugins/codex/skills/powerops-verify/`, `plugins/codex/skills/powerops-review-security/`), `tests/PowerOps.Cli.Tests/RoleEvalTests.cs` and `tests/PowerOps.Cli.Tests/PluginManifestTests.cs`, and `docs/examples/ephemeral-*` and `docs/examples/powerops/ephemeral-*`. A full signed plan, a fresh review and the `tier-L` pull request label, which only the owner applies. The `protected-paths` check (`.github/scripts/protected-paths.sh`, run from `main`) fails without it, and fails when the latest `labeled` or `unlabeled` event of `tier-L` is not the owner's `labeled` event.
- The check diffs immutable git commits, not the API's file list: the pull request's head commit against its one merge base with the base commit, with renames, so a change takes no edit that `main` made after the branch. In every tier, it fails when an added line under `docs/` or `skills/`, or in `README.md`, holds a local `/home/` path or `file://` URL (a new file, a file renamed in from elsewhere and a binary file are read whole), when such a file is a submodule or its added lines cannot be counted exactly, when the base and head have no merge base or more than one, and when the base branch is not `main` or the head or base moved after the event.

## Ecosystem changes

Microsoft's tools, docs and agent skills change often. [docs/ecosystem/README.md](docs/ecosystem/README.md) is the procedure.

- Before you plan or change anything that calls or describes an external Microsoft service, CLI, API, skill or MCP server, read its rows in `docs/ecosystem/compatibility.md` and its open entries in `docs/ecosystem/changes.md`. Verify first when the evidence is older than 90 days or in doubt, and put what you verified in the plan.
- When an integration breaks or a dependency changes, investigate it (mode C) before fixing. When the `Ecosystem watch` issue is open or someone asks, run the weekly review (mode A).
- A docs-only edit or internal refactor needs none of this. A finding changes code only through the usual plan, build and review, and a tool pin moves only with a test of the new version.

## Recipes

Step-by-step recipes for adding a rule, reader, command or fixture, and for updating goldens, live in [CONTRIBUTING.md](CONTRIBUTING.md).
