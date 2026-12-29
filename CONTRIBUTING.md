# Contributing to PowerOps

Thanks for helping out. Every test is offline: none contacts a Power Platform tenant, and none needs `pac` or `az`, so you can build, test and contribute with just the .NET SDK. The [roadmap](docs/FOUNDATION.md) lists the commands that do read a tenant when you run them yourself.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download) (see `global.json`)

## Build, test, format

```sh
dotnet build
dotnet test
dotnet format            # fix formatting
dotnet format --verify-no-changes   # what CI runs
```

Some tests skip themselves instead of failing:

- `PackedToolTests` packs and installs the real tool, which is slow. Set `POWEROPS_SKIP_E2E=1` to skip it.
- The tests of the scripts under `action/` and `docs/examples/` need `bash`, and some need `jq` or `git` too. They skip on Windows and when a program is not on `PATH`. CI sets `POWEROPS_REQUIRE_TOOLS=1` on Linux, so a missing program fails there instead of skipping; you can set it too to see every script test run.
- A few tests skip where the file system has no symbolic links or no line breaks in file names, or where a culture is not installed, and a few others skip on Windows or where a file lock does not apply.

## Lock files

PowerOps.Cli and PowerOps.Core, the projects the Action builds, each have a `packages.lock.json`; the test projects have none. After you add or change a `PackageReference`, run `dotnet restore --force-evaluate` and commit the lock files. CI and the Action restore in locked mode, so a stale lock file fails with NU1004. A Dependabot NuGet PR needs `dotnet restore --force-evaluate` run on its branch and the lock files committed before it can merge, because Dependabot may leave a lock file stale (for example PowerOps.Cli's when the bump is in PowerOps.Core) ([dependabot-core#13950](https://github.com/dependabot/dependabot-core/issues/13950)).

CI also fails on a package with a known vulnerability, direct or transitive; a local build only warns (NU1901 to NU1904 stay warnings, see `Directory.Build.props`).

- The step cannot tell a clean result from a source with no vulnerability data (nuget.org has it, and a network failure fails the step).
- There is no allow-list. When an advisory is on a transitive package and no update of the package that brings it in fixes it, pin the transitive package by hand with a direct `PackageReference` to a fixed version.

## Commits

Use [Conventional Commits](https://www.conventionalcommits.org/): `feat`, `fix`, `docs`, `chore`, `refactor`, `test`, `ci`. Mark breaking changes with `feat!` (or `fix!`, etc.). Releases and the changelog are generated from these by release-please.

## Releases

Releases are GitHub Releases only; PowerOps is not published to NuGet. release-please keeps a release pull request open on `main` and stamps the version into `Directory.Build.props`, `.release-please-manifest.json`, both `plugin.json` files and the changelog. Never edit those versions by hand.

Merging the release pull request cuts the release: release-please tags it `PowerOps-v<version>` and creates the GitHub Release. Three jobs of `.github/workflows/release.yml` then run, each only when a release was created:

- `assets` (read-only token) checks out the tag, packs the tool in locked mode without the commit in its version, and runs `.github/scripts/release-assets.sh`, which publishes the self-contained single-file binaries `powerops-linux-x64` and `powerops-win-x64.exe` (not trimmed), zips `powerops-sample.zip`, and writes `SHA256SUMS` over those and the package. Each runtime is restored first and its restore held to the committed lock files before anything builds; the .NET runtime and apphost packs are in no lock file, so the script prints the runtime version each binary bundles. `.github/scripts/release-check.sh` then stops the job unless the folder holds exactly those five files, `SHA256SUMS` checks, and the packed tool and the Linux binary both print that version. The job runs the Linux binary on the sample and keeps the five files as the run's `release-assets` artifact for 30 days.
- `windows` (no token) downloads them and runs the Windows binary: its `--version` must print the release version, and it analyzes the sample.
- `publish`, the only job that can write, builds nothing: it downloads the files, checks `SHA256SUMS`, records one build provenance attestation for the four files it lists, and attaches all five to the release, never replacing a file already there.

If a job fails before anything is attached, fix the cause and use "Re-run failed jobs" on that run, within 30 days: in practice GitHub gives the re-run the outputs of the jobs that passed, so the failed jobs run again for the same release, though GitHub's page on re-runs doesn't say so. If the upload stopped part-way, a re-run fails on the first file already attached; finish it from the run's own files, which are the attested ones:

```sh
gh run download <run-id> -n release-assets -D artifacts
(cd artifacts && sha256sum -c SHA256SUMS)
gh release upload PowerOps-v<version> <each missing file, from artifacts/>
```

If the re-run skips the jobs, or the artifact is gone, and nothing is attached yet, build and attach the five files by hand from a clone, on Linux with `jq` and `zip`, as below. Files attached this way have no attestation, and their Windows binary was not run, so run it on Windows before you announce the release. If some files are already attached and the artifact is gone, stop: a new build has other hashes, so it can't finish a half attach.

```sh
git checkout PowerOps-v<version>
dotnet pack src/PowerOps.Cli -c Release -o artifacts -p:RestoreLockedMode=true -p:IncludeSourceRevisionInInformationalVersion=false
bash .github/scripts/release-assets.sh artifacts -p:IncludeSourceRevisionInInformationalVersion=false
bash .github/scripts/release-check.sh <version> artifacts
gh release upload PowerOps-v<version> artifacts/PowerOps.<version>.nupkg artifacts/powerops-linux-x64 artifacts/powerops-win-x64.exe artifacts/powerops-sample.zip artifacts/SHA256SUMS
```

A cause in the files at the tag can't be fixed this way; it needs a fix on `main` and a new release.

To check a release, download its files from its page, then, for each file you downloaded:

```sh
sha256sum -c --ignore-missing SHA256SUMS
gh attestation verify <file> --repo Chrome71/PowerOps
```

The GitHub Action runs the release that `action.yml` pins: `PO_RELEASE` (the version) and `PO_RELEASE_SHA256` (the hash on the package's line of `SHA256SUMS`: its first 64 characters, not the whole line), both quoted, in its `Install PowerOps` step. With both empty, as before the first release, it builds from source. After a release, check it as above, then open one pull request that sets both values; CI's `action` job then runs the downloaded release. The `Pin drift` workflow warns while the pin is not the latest release.

- Don't move the pin while a promotion's plan waits for its apply: a plan file applies only with the build that made it, so the apply would be refused until the plan runs again.
- The action's scripts in `action/`, and the `powerops` calls in `action.yml`'s own steps, run against the pinned release, not the code beside them. A change that needs a newer command or flag waits for the release that has it, and the pin that names that release. `Pin drift` warns when `action/` changed after the pinned release; it does not watch `action.yml`, which the pin's own pull request edits.

## Recipes

Every recipe ends with the same checks, so run them last: `dotnet build`, `dotnet test`, `dotnet format --verify-no-changes`. Test paths are built with `Path.Combine` segments and `Golden.RepoRoot` (`tests/Shared/Golden.cs`).

### Add a rule

1. Pick the next free id (`POxxx`: one after the highest in `docs/rules/`). Severity `Error` means the import or a run breaks; `Warning` means risk.
2. Add a test first in `tests/PowerOps.Core.Tests/Rules/ErrorRuleTests.cs` or `WarningRuleTests.cs`: build a `Solution` (the model is `src/PowerOps.Core/Model/Solution.cs`) with the helpers in `Rules/Builders.cs` (`B.Empty()`, `B.Flow(...)`, `B.Ref(...)`, `B.Env(...)`) and assert on `rule.Evaluate(s)`. Add a fires case and a quiet case. Run it and see it fail; `dotnet test --project tests/PowerOps.Core.Tests` runs only that project.
3. Create `src/PowerOps.Core/Rules/POxxx<Name>.cs`: `public sealed class` implementing `IRule` (`Id`, `Severity`, `Title`, `Fix`, `Evaluate(Solution)`; see `PO011FlowOff.cs`). `Fix` is one imperative plain sentence, with no Markdown and no URL. Each `Finding` is `(RuleId, Severity, Message, File, Component)`.
4. Register it in `Analyzer.Rules` in `src/PowerOps.Core/Rules/Analyzer.cs`.
5. Create `docs/rules/POxxx.md` with the same sections as the other pages, in this order: the `# POxxx: <Title>` heading, `Severity:`, `## What it finds`, `## Why it matters`, `## How to fix`, `## Sources`, `## Suppress` (copy the Suppress text from `PO011.md`). The Sources section is one line: `Sources: [Page title](https://learn.microsoft.com/<path>). verified: yyyy-MM-dd`, with the date you checked the page. State only what the linked pages support; say where a behavior comes from observed exports instead.
6. Add a row to the rule table in `docs/rules/README.md`. If a fixture should trigger it, see "Add a fixture".
7. Update goldens (see "Update goldens" below). `RuleDocsTests` and `RulesCommandTests` fail if the docs page, its Sources line or the rule list is missing.

### Add a reader

1. Write a test in `tests/PowerOps.Core.Tests/Readers/` first. `TempFolder` builds a small folder layout from inline text; `tests/Shared/SolutionZip.cs` builds a zip.
2. Readers turn files into the `Solution` record (`src/PowerOps.Core/Model/Solution.cs`). `XmlUnpackReader` (unpacked folders) and `ZipReader` (exported zips) only list and open files, then call `SolutionParser.Parse(SolutionFiles)` in `src/PowerOps.Core/Readers/`. A new input layout is a new reader class that builds a `SolutionFiles` (path list, read function, manifest path, customizations path) the same way; a new kind of component is a new parse step in `SolutionParser.cs` plus a new field on `Solution`.
3. Wire the reader into `SolutionLoader.Load` and `SolutionDiscovery.Find` so `powerops analyze` finds it. Keep reads capped through `ReadBudget` and never follow symlinks or paths outside the solution (zip-slip).
4. Errors must be `InvalidDataException` whose message starts with the path (see `SolutionLoaderTests`).
5. Update goldens if findings change, and the `analyze` text in `docs/COMMANDS.md` if the supported layouts change.

### Add a command

1. Create `src/PowerOps.Cli/<Name>Command.cs`: `public static class <Name>Command` with `Create(TextWriter output, ...)` returning a `System.CommandLine` `Command` with `SetAction` (see `RulesCommand.cs`). Return the exit code: `0` ok, `1` findings or violations, `2` usage error, `3` unreadable input or internal error. A command that a hook runs exits only `0` or `2`, because a hook blocks only on `2` (decision 39 in [maintainers/BUILD-PLAN.md](maintainers/BUILD-PLAN.md)). Writes happen only behind an explicit flag, and go through `SafeWrite.WriteText` (`src/PowerOps.Core/Output/SafeWrite.cs`) after a `SafeWrite.Refusal` call before the command's work that exits `2` (see `AnalyzeCommand.Run`); `WriteSitesTests` fails on any other `File.WriteAll*`, `FileMode.Create*` or `new StreamWriter(` in `src/`.
2. Register it in `src/PowerOps.Cli/Program.cs` with `root.Subcommands.Add(<Name>Command.Create(...))`.
3. Put report-building logic in `src/PowerOps.Core/Output/`, so the command stays thin and Core tests cover it.
4. If the command prints JSON: add `schemaVersion` first using `JsonOutput.SchemaVersion` (`src/PowerOps.Core/Output/JsonOutput.cs`), create `docs/schemas/<name>.schema.json`, add a row to `docs/schemas/README.md`, add a `(prefix, schema)` entry to `Map` in `tests/PowerOps.Cli.Tests/OutputSchemaTests.cs`, and check a golden of the output with `Golden.Verify(output, "<name>.json")`. `OutputSchemaTests` validates every `tests/golden/*.json` against its schema and fails for a golden or a schema without a match.
5. Tests: add `tests/PowerOps.Cli.Tests/<Name>CommandTests.cs` that calls `Program.Run(args, outWriter, errWriter)` and checks the exit code, output and golden (see `RulesCommandTests.cs`).
6. Add the command to the usage block in `docs/COMMANDS.md` with a section for it, and a row to the command table in `README.md`, and update goldens.

### Add a fixture

1. Fixtures live in `tests/fixtures/<name>/`: an unpacked solution (`Other/Solution.xml`), or a zip in `tests/fixtures/zips/`. Public Microsoft samples stay unmodified; your own export is made with `pac solution export`, then `pac solution unpack`.
2. Scrub before committing: no tenant or environment URLs, environment ids, user names, emails, secrets or binary app files (`*.msapp` cache the environment URL). Use fake values such as `contoso.sharepoint.com`, and rename the publisher display name.
3. Describe it in `tests/fixtures/NOTICE.md`: source repo, path and commit with its licence text for third-party files, or "made for this project" with the scrub list for your own. Say what was trimmed.
4. Add a test in `tests/PowerOps.Core.Tests/Rules/FixtureRuleTests.cs` (or `tests/PowerOps.Core.Tests/FixtureTests.cs` for structure) that loads it with `SolutionLoader.Load(Path.Combine(Golden.RepoRoot, "tests", "fixtures", ...))` and asserts the findings.
5. `ReportTests` analyzes the whole `tests/fixtures` folder, so a new fixture changes the `analyze-fixtures.*` goldens: update them.

### Update goldens

1. `POWEROPS_UPDATE_GOLDEN=1 dotnet test` rewrites `tests/golden/*` and the skill copies in `plugins/*/skills/` (run it after any change to `skills/`). The golden self-test fails in this mode; that is expected.
2. `git checkout tests/golden/selftest.txt`: update mode wrongly rewrites it, and its test needs the original.
3. Run a normal `dotnet test`. This is needed because the schema test lists the golden files before the update run writes new ones.
4. Read `git diff tests/golden plugins` and check that only the intended lines changed.

## Pull requests

- The PR title is a Conventional Commit.
- New logic comes with tests.
- `dotnet format --verify-no-changes` passes.
- Keep the change focused; open an issue first for anything large.

By participating you agree to the [Code of Conduct](CODE_OF_CONDUCT.md).
