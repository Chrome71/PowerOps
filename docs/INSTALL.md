# Install PowerOps

The quick paths are in the [README](../README.md#install). This page has the detail. The release binaries need nothing else; the tool package and a clone need the .NET 10 SDK.

## From a release

PowerOps is not on NuGet: it ships as [GitHub Releases](https://github.com/Chrome71/PowerOps/releases). Each release carries five files:

- `powerops-linux-x64` and `powerops-win-x64.exe`: the whole CLI in one file each, with the .NET runtime inside, so they need no .NET SDK. They are for x64 Linux (glibc) and x64 Windows.
- `PowerOps.<version>.nupkg`: the same CLI as a .NET tool package, for `dotnet tool install` (needs the .NET 10 SDK).
- `powerops-sample.zip`: a small solution and two flow tests to try PowerOps on; its `README.md` names the result to expect.
- `SHA256SUMS`: the SHA-256 of the other four.

On Linux, download `powerops-linux-x64` and `SHA256SUMS` into an empty folder, then in that folder:

```sh
sha256sum -c --ignore-missing SHA256SUMS
chmod +x powerops-linux-x64
mkdir -p ~/.local/bin && mv powerops-linux-x64 ~/.local/bin/powerops
powerops --version
```

`--ignore-missing` checks the files you downloaded and skips the rest of the list. If `powerops --version` is not found, add `~/.local/bin` to your PATH. Keep the name `powerops`: the plugins and skills call it by that name. Like any .NET program on Linux it needs the ICU library (`libicu`), which most distributions install.

On Windows, download `powerops-win-x64.exe` and `SHA256SUMS`, compare `(Get-FileHash powerops-win-x64.exe).Hash` with the file's line in `SHA256SUMS` (it prints upper case), rename the file `powerops.exe` and move it to a folder on your PATH. It is not code-signed, so SmartScreen may warn the first time it runs.

The tool package instead: download it and `SHA256SUMS` into an empty folder, check it, and install it from that folder only:

```sh
sha256sum -c --ignore-missing SHA256SUMS
dotnet tool install --global --source . PowerOps --version <version>
```

`gh attestation verify <file> --repo Chrome71/PowerOps` checks that the release workflow built a file; it works for each of the four. A release prints its plain version for `powerops --version`; a build from a clone prints the version and its commit, `<version>+<commit>`, so a plan or report names the build that made it. From a clone, `bash .github/scripts/sbom.sh` generates a deterministic offline CycloneDX 1.5 SBOM directly from the committed `packages.lock.json` files.

## Verify an offline installation

Work in an empty folder. Check the executable, sample archive and checksum list came from the same trusted release. Verify the sample before extracting it. Change into the extracted `powerops-sample` folder. Run each line separately so you can see the exit code and any notes on stderr.

```sh
powerops --version
powerops doctor
powerops rules
powerops analyze solution
powerops test solution --tests tests
```

| Observation | What to do |
|---|---|
| Version or rule list unavailable | Check PATH and confirm which copy runs. On Linux use `command -v powerops`. In PowerShell use `Get-Command powerops`. |
| Doctor exits 1 and names a missing `pac` or `az` | Continue with the sample. Do not attempt a live check. Record the missing tool. |
| Doctor reports a stale or mixed plugin version | Check the active client and project scope. A different project can have its own copy. Resolve the mismatch before relying on agent integration. |
| Doctor reports a plugin as not installed or not read | Keep that integration unverified even when doctor exits 0. Check the client directly. |
| Sample analysis exits 0 | Expect PO005 and PO006 as warnings. PO014, PO018 and PO036 cannot inspect the omitted Canvas package. Keep that gap in the handoff. |
| Both simulated cases pass | Record the two passes. Do not infer that cloud connections, sign-in or live flow behavior were tested. |

## Verify an agent client

Use one skill source per client. Check the selected plugin version and its location in the client. The offline doctor reads only a Claude Code installation record. Even a matching version tells you nothing about stale files, activation or the current Codex session.

1. Compare the seven PowerOps skill directories with a trusted checkout of the same version. Use `plugins/claude/skills` for Claude Code and `plugins/codex/skills` for Codex. The Claude copy adds fresh-context settings for five roles. Compare file names and bytes in each directory, including any extra files. Keep local edits private. Never load instructions from an untrusted project just to check them.
2. For a repository install, run `powerops skills install` in an empty scratch repository first. Compare with the installed copy. Repeating the same install should report unchanged files. A conflict exits 1 without writing. Inspect the conflict and back up local edits before deliberately choosing `--force`. A forced install overwrites the named files but leaves unrelated and obsolete files in place. A linked destination is refused.
3. Start a fresh session in a trusted project. Check that the expected skills and tools appear. Record the CLI build, client, plugin, negotiated protocol and tool list separately. A missing tool or a disabled plugin remains unverified. This file comparison cannot verify a running client.
4. Review [client limitations](HARNESS.md) and the [operator handoff](HANDOFF.md#the-steps) before planning a change. A missing or cancelled confirmation must stop promotion. After a lost response, check [recovery](RECOVERY.md) before any retry. These installation checks require no live sign-in, tenant command or model request.

## From a clone

To contribute or run an unreleased commit, install from a clone (needs the .NET 10 SDK):

```sh
dotnet pack src/PowerOps.Cli -c Release -o artifacts &&
  dotnet tool install --global --source artifacts PowerOps
powerops --version
```

`--source` makes the install use only `artifacts`. Leave it out and the install looks the name `PowerOps` up on nuget.org, where it is not registered, so it could install whatever package someone registers under it.

PowerShell 7 runs that block as written. Windows PowerShell 5.1 has no `&&`, so the block doesn't parse there: run its two commands one at a time, the second only if the first succeeded.

## Update

Update a release binary by replacing the file with the new release's, checked the same way. Update a build from a clone: uninstall, then pack and install again. Its package keeps the version of the last release, whatever the commit, so installing or updating over the installed tool keeps the old build. Run this as its own command, not chained to the install: uninstalling fails when the tool is not installed.

```sh
dotnet tool uninstall --global PowerOps
dotnet pack src/PowerOps.Cli -c Release -o artifacts &&
  dotnet tool install --global --source artifacts PowerOps
```

On Windows the uninstall also fails, with `Access to the path ... is denied`, while a `powerops mcp` server runs from the tool's folder, and each Claude Code or Codex session that uses PowerOps starts one. Close those sessions first. Codex's daemon can keep a server running after its session ends: `codex app-server daemon stop` ends it, and `Get-Process powerops` shows whether any is left. The plugin updates separately: see [Use from an agent](USE-WITH-AGENTS.md#planning-skills).

After an update, compare the commit that `powerops --version` prints (see above) with `git rev-parse HEAD` in the clone. The version alone proves nothing, because every build between two releases has the same one.

## Platforms

PowerOps supports Windows and Linux. CI builds and tests both on every pull request, and the hand runbook has been run on Windows ([what is not verified](FOUNDATION.md#8-research-topics-still-open)). macOS is not supported or tested: it may work, but it is out of scope.

## Side-by-side .NET 10 LTS and .NET 11 STS

PowerOps targets `.NET 10.0` LTS (`global.json` pins the `.NET 10` SDK band). Both `.NET 10.0` LTS and `.NET 11.0` STS share the same `2028-11-14` end-of-support date, and Microsoft's `pac` and `msagent` CLIs target `net10.0`, so PowerOps stays on `.NET 10` LTS (`ECO-0060`).

On a machine where `.NET 11` is installed as the system SDK, install a side-by-side `.NET 10` SDK (or use the self-contained release binary, which needs no SDK) and point the shell at the `.NET 10` installation before building or running the tool package:

```sh
export DOTNET_ROOT="<path-to-dotnet-10-sdk>"
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_MULTILEVEL_LOOKUP=0
dotnet --version
```
