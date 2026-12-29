# Command reference

Every `powerops` command with its options, output and exit codes. Install PowerOps first: [Install](../README.md#install).

## Usage

The following plan authoring and conformance commands belong to this development checkout. Check the installed help first. Use a new folder for the example draft. With an existing readable solution, the last of these three commands reports incomplete and exits 1. The default draft has no solution requirements.

```sh
powerops plan init docs/plans/demo --title "Offline demo"    # create plan.md and decisions.md
powerops plan log docs/plans/demo --question "Source?" --answer "Example export" --by agent    # append a decision
powerops conform docs/plans/demo path/to/solution --format json    # inspect the contract offline
powerops doctor                       # check this machine, offline: the powerops version, pac and az on PATH, the Claude Code plugins (--live adds the sign-ins and licence names)
powerops analyze                      # find solutions under . (unpacked XML folders and exported .zip files)
powerops analyze path/to/solution.zip path/to/unpacked --format json --out report.json
powerops analyze path/to/solution.zip --show-values   # the same findings, with the URLs in them and on stderr printed, not replaced by [redacted URL]
powerops rules                        # list every rule with its severity, title and fix (add --format json for machine output; --json is the older spelling, and wins over --format text)
powerops diff old.zip new.zip         # compare two versions component by component (zip or unpacked folder; --format text|json|markdown, --out <file>)
powerops manifest path/to/unpacked    # list a solution's files with a SHA-256 for each and one digest (a .zip prints its SHA-256); with two unpacked folders, compare them file by file; --format json prints the same as JSON
powerops inventory path/to/solution    # what a solution connects to and what makes it premium: connectors, HTTP actions, request triggers, child flows, licence drivers (--format text|json|markdown, --out <file>, --show-values)
powerops dlp path/to/solution --policies policies.json   # check a solution against a dated DLP policy snapshot (--environment <id>, --format text|json, --out <file>)
powerops test path/to/solution --tests tests/flows   # run offline flow tests (*.flowtest.json) against the cloud flows, with mocked connector actions (--format text|json|markdown, --out <file>)
powerops settings generate path/to/solution --out deploymentsettings.json   # pac deployment settings with empty values to fill in
powerops settings validate path/to/solution --settings deploymentsettings.json   # missing or extra entries, empty connection ids and values
powerops settings apply solution.zip --settings deploymentsettings.json   # dry run: the target, the pac command, each cloud flow new or existing
powerops settings apply solution.zip --settings deploymentsettings.json --apply --target "Contoso Dev"   # import through pac, then check the flows are on
powerops drift --solution MySolution --env <dev> --env <test>   # compare one solution across environments or saved snapshot files (--save <dir>, --format text|json|markdown, --out <file>)
powerops drift --solution MySolution --env <dev> --env <test> --save snapshots/   # the same, and write snapshots/MySolution.<environment name>.json for each environment
powerops drift --solution MySolution --env <dev> --save snapshots/   # one environment: write its snapshot and report its own checks (the first snapshot)
powerops drift --solution MySolution --env "snapshots/MySolution.Contoso Dev.json" --env "snapshots/MySolution.Contoso Test.json"   # compare saved snapshots, offline
powerops deploy plan exports/ --target <test>   # what importing the solution zips in exports/ would do to the target: order, install, upgrade or skip, deletions, layers, settings, flow states (reads the target only)
powerops deploy plan exports/ --target <test> --save exports/powerops-plan.json --format markdown --out plan.md   # the same, with the Markdown for a PR and the plan file from one read
powerops deploy apply exports/powerops-plan.json --target <test>   # dry run: plan again against the target, refuse if it differs from the reviewed plan, say what would be imported
powerops deploy apply exports/powerops-plan.json --target <test> --apply   # import the reviewed plan through pac, then check each cloud flow
powerops deploy apply exports/powerops-plan.json --target <test> --require-reviews   # guarded dry run with current release evidence
powerops deploy gate exports/powerops-plan.json   # a PreToolUse hook: reads the hook's JSON on stdin; exit 0 allows the call, exit 2 blocks it and says why on stderr
powerops baseline                     # accept today's findings: writes powerops-baseline.json
powerops analyze --baseline powerops-baseline.json   # report only findings that are not in the baseline
powerops mcp                          # run an MCP server over stdio for agents: its tools run the commands above and return their JSON
```

### Writing files

Every file PowerOps writes (`--out`, `--save`, the baseline file, the plan that `plan sign-off` edits, the skill files of `skills install`) goes through one rule.
A target that is a symbolic link is refused with exit `2` and an `error:` line, before the command does its work, and the file behind the link is not touched; for `skills install` that includes a link at a skill file or at a folder on the way down from the repo folder (the repo folder itself may be a link), so `.agents/skills` as a link to `.claude/skills` is refused too.

A target that is a file the command was given as an input is refused the same way: an `analyze`, `baseline`, `inventory` or `dlp` zip, `--baseline`, the `--policies` snapshot of `dlp`, the two solutions of `diff`, the path of `test`, the solution of `settings generate`, an `--env` snapshot file of `drift`, the plan file of `deploy apply`.

The files a scan found count too: the zips and `solution.yml` files that `analyze`, `baseline`, `diff`, `inventory`, `dlp` and `test` found under a folder, the `*.flowtest.json` files `test` found, and the zips and settings files in the folder of `deploy plan` or beside the plan file of `deploy apply`; each command lists them before the refusal, which stays before its work and before any read of a tenant.
The files a reader opens inside an unpacked solution folder do not count, so a report can still be written into the folder it scanned, as the Action does with `powerops-plan.json`.
A sign-off write refused by SafeWrite exits `2`.

A target is taken as .NET takes every path on every OS: `..` is collapsed first, so `--out dl/../x.json` with `dl` a link to `sub/deep` names the `x.json` beside `dl` (a shell would name `sub/x.json`), which is also the file the commands' readers open for that spelling; then it is resolved once through every link on the way, one name at a time as `realpath` does (a `..` inside a link's target is taken in the link's target), and that one path is checked and written.
Each input is taken the same way and the results are compared, with case ignored on Windows and macOS.
A link loop, or more than 40 links on the way, at the target or at a named input is refused with exit `2`.
So `--out /proc/self/cwd/in.zip` and `--out self/in.zip` with `self` a link to `.` are refused when `in.zip` is an input.
It does not see 8.3 names, `\\?\` paths or Unicode normalization, and a link swapped in after the check needs write access to the folder.

An empty name or an existing folder as the target is refused with exit `2` too, and `deploy apply --out` checks before any import that a file can be created in its folder (a device such as `/dev/null` is written in place, so it skips that check), so the report of imports that ran is not lost to a read-only folder.

A regular file is written to a temp file in its folder (`.powerops-<hex>.tmp`) and moved over the target, so a crash leaves the old file whole, and an existing file keeps its Unix mode (its owner, ACL, extended attributes and hard-link count are not kept).
A regular file whose length cannot be set (a filesystem that refuses it) is not written in place: the write exits `3`.
A killed process can leave the temp file behind.
`/dev/null`, `/dev/stdout`, `/dev/stderr`, `NUL` on Windows and a pipe (FIFO) named by its own path are written in place, as before; a link to a device or a pipe is refused like any link, so name the device itself.

Known limits, each now exit `3` where an in-place write worked:

- a single file bind-mounted into a container as `--out`,
- a folder that allows writing the file but not creating a file,
- and a sticky world-writable folder such as `/tmp` where a rename over another user's file is refused.

The MCP `deploy_plan` `save` is the exception: it refuses a file or a link that exists.

### Values in outputs

Some outputs quote values from the solution.
In `analyze` (with `--show-values`; the `baseline` file always), in every format, PO006 and PO014 put the URL they found into the finding's message and component.
The other rules quote names (of flows, apps, tables, connection references and other components), counts and file paths, and no finding quotes an environment variable's default or current value.

With `--show-values`, `diff` prints an environment variable's `defaultValue` before and after (cut to 100 characters), and never its current value, an agent's instructions or a flow's definition.
`test` reports quote values from the solution and the test files.
`drift` prints no variable value (its snapshot files hold hashes), and `deploy plan` and `deploy apply` print no setting value or connection id.

`analyze` and `diff` replace the URLs and the `defaultValue` text by default (since M92), and `--show-values` prints them; `--redact` is accepted and changes nothing.
No other command has either option. The MCP `analyze` and `diff` tools always replace them.
A baseline file and the MCP `baseline` tool keep the URLs, because a baseline must match the unredacted findings, so treat a committed baseline file as holding the URLs its findings name.
In a public repository, treat what the Action writes as public ([Public outputs](GITHUB-ACTION.md#public-outputs)).

## doctor

### Synopsis

```sh
powerops doctor                       # offline: the powerops version, pac and az on PATH, the PowerOps and Microsoft plugins installed in Claude Code
powerops doctor --live                # the same, then the pac and az sign-ins and the names of the signed-in account's licences (reads only)
powerops doctor --format json         # the same checks as JSON
```

### Options

- `--live`: after the offline checks, run the three calls below. Without it nothing reads a tenant.
- `--format text|json` (default `text`).

### What it does

Plain `doctor` starts no process and opens no connection.
It prints the `powerops` version (as `--version` does), whether `pac` and `az` (`az.cmd` on Windows) are on PATH, found by the lookup the `pac` and `az` calls use (absolute PATH entries only), and which plugins Claude Code has installed.
It reads Claude Code's plugin record, `installed_plugins.json` in its plugins folder: `CLAUDE_CODE_PLUGIN_CACHE_DIR` when that is set, else `plugins` in `CLAUDE_CONFIG_DIR`, else `~/.claude/plugins`; a variable set only in a Claude Code settings `env` block is not seen.
The PowerOps plugin is `powerops@powerops`; Microsoft's plugins are those from the marketplaces `power-platform-skills`, `dataverse-skills`, `skills-for-copilot-studio` and `fabric-collection`, printed with their marketplace, because two of them have a plugin called `dataverse`.
The current build compares all recorded PowerOps plugin versions with the CLI release number. A clone's commit suffix is omitted from that comparison. A different version in any scope gives `failed` and exit 1. Multiple project scopes can refer to different installations. Confirm which copy the current project uses before changing anything.

A matching record cannot establish file integrity, enablement or the active copy. Blank or unusable PowerOps versions and scopes give `not read`. Earlier releases can report an installed version as `ok` even when it differs. [Check the installed files separately](INSTALL.md#verify-an-agent-client).
Claude Code documents where the file is and what each install records, not the file's whole shape (the one read was seen with Claude Code 2.1.326), so a record of another shape, over 1 MB, or unreadable shows `not read`, never `not installed`.
Codex's plugins are not read.

`doctor --live` then runs, 30 seconds each, with fixed arguments:

1. `pac org who`, for the environment `pac` is signed in to; only its `Friendly Name:` line is kept, as `plan facts` does.
2. `az account show -o none`, which prints nothing. It passes when an account is selected, which doesn't prove a token can be issued: in one Windows run it passed while `drift` and `deploy plan` got no token. So the line says `an account is selected (no token requested)`, and the licence read is the first token request.
3. Only when step 2 passed, the planning skill's licence read of the signed-in account's own licences: `az rest --method get --url https://graph.microsoft.com/v1.0/me/licenseDetails --query value[].skuPartNumber -o tsv`.
   Each line it prints is a part number, mapped to a product by section 3 of the planning skill's [`licensing.md`](../skills/powerops-plan/references/licensing.md), read from the copy inside PowerOps. Only product names are printed, with a count of part numbers the table doesn't list (a bundle such as Microsoft 365 E3 is not in it).
   An error, a timeout, an empty list or a line with a control character prints only `the licence read failed`, as `not read`: Microsoft Graph may refuse the read for an account with no directory role, which is the planning skill's case for asking instead.

The `pac` line and the `az` lines can be different accounts: each tool has its own sign-in.
`doctor` never prints an account, a tenant, a URL, an account, tenant or environment id, a part number, or anything a failed call printed.
It doesn't read the environment's type (`environment type: not read`): Dataverse's `RetrieveCurrentOrganization` returns an `OrganizationType`, but Learn's sample leaves it out and no page maps its values to environment types.
It lists no other environment, reads no other person's licences, and writes nothing.
The live path has been tested only against fake `pac` and `az`; it has not been run against a tenant.

### Output

One line per check: the check, its status and, after ` - `, a detail: the version, the environment's name, product names, or for any other status, what it blocks and what to do.
The checks, in order: powerops, pac, az, powerops plugin, Microsoft plugins, and with `--live` pac sign-in, az sign-in, licences and environment type.
A status is `ok`, `missing`, `not installed`, `failed` or `not read`.
Without `--live` the last line says what was not checked.

The JSON ([schema](schemas/doctor.schema.json)) has `schemaVersion`, `live` and `checks`, each with `id` (`powerops`, `pac`, `az`, `powerops-plugin`, `microsoft-plugins`, `pac-sign-in`, `az-sign-in`, `licences`, `environment-type`), `status` (`ok`, `missing`, `not-installed`, `failed`, `not-read`) and `detail`.

### Exit codes

| Exit | Meaning |
|---|---|
| 0 | No check is missing or failed. Read the rows for unchecked items. |
| 1 | A required executable for a live operation is missing, a recorded PowerOps plugin version differs or a sign-in failed. |
| 2 | Usage error. |
| 3 | Internal error. |

`not installed` and `not read` never change the exit code, a failed licence read included.
`1` doesn't mean PowerOps can't run: the commands that work on files need neither `pac` nor `az`, so read the lines, not only the exit code.

### Agents

An agent runs plain `doctor` freely.
It runs `doctor --live` only under the planning skill's condition for the licence read: the person named the environment and said `az` is signed in, and, as for `plan facts`, the environment `pac` is signed in to is the one they named.
Without that, the skill's fallback question stands.

## analyze and baseline

`analyze` is offline and read-only.

### Options

Options:

- `--format text|json|sarif|markdown` (default `text`),
- `--out <file>` (write the report to a file instead of stdout),
- `--fail-on error|warning|none` (default `error`),
- `--baseline <file>` (drop findings listed in a baseline file before reporting and before the exit code; the summary counts them as `baselined`),
- `--show-values` (print the URLs in findings, notes and stderr; by default each URL, that is text that starts with a scheme and `://` such as `https://`, in every finding's message and component, every not-checked note and every line on stderr (but a usage error about the options, which quotes only the command line) is replaced with `[redacted URL]`, in all four formats and in the `--out` file; punctuation right after a URL goes with it; the help links that come from the rule list, `helpUri` and the Markdown's rule links, stay, and names, paths and versions are not changed; the baseline is matched before the findings are redacted, so `--baseline` drops the same findings with or without `--show-values`; a SARIF finding's `poFinding/v1` fingerprint is taken over the printed text, so the first upload after M92 closes the code scanning alerts of the findings that held a URL and opens new ones, once, and so does each later switch of `--show-values`; and by default two findings that differ only in their URL read the same and share one fingerprint, so code scanning can show them as one alert, which `--show-values` keeps apart),
- and `--redact` (accepted and changes nothing, the default since M92; with both options, `--show-values` wins).

### What it does

It reads unpacked XML folders (`Other/Solution.xml`), exported zips and the YAML layout that Dataverse Git integration commits: point it at the folder that holds `solutions/`, and each `solutions/<name>/solution.yml` is reported as its own solution, with its components picked by its `solutioncomponents.yml`.

Canvas app formulas are read from the `Src/*.pa.yaml` files: in the YAML layout from the folder, and in the XML layouts from inside each `.msapp`, in memory (PO014, PO018, PO036).
An app whose `.msapp` has no `Src` (an older app, until it is resaved in Studio) prints a `note:` line, and so does an `.msapp` that isn't a zip, such as an empty file or a Git LFS pointer, which is not opened; an app whose metadata names a `CanvasApps/<file>.msapp` that the solution doesn't hold, as in a Git folder where canvas packages are kept out of Git, is not read and prints a `note:` line naming the app and the missing package.
A declared YAML app with no expanded source also gets a note. Editor state alone provides no formulas to check. When a source file is empty or has an unrecognized app, screen or component structure, PowerOps names it in `notChecked` and keeps findings from readable files. A valid screen can have zero formulas.
When a declared workflow or canvas app lacks matching metadata, `notChecked` names the affected rules. The same applies to a missing workflow category or a cloud flow without a body. A JSON file explicitly named by a workflow but absent on disk still causes exit 3. A reference or table can be used by a component omitted from the export. PowerOps withholds unused-reference and unused-table findings in that case.

- Power Pages components are read from the `powerpagecomponents/` folder and `.powerpages-site/` YAML folders of the enhanced data model in a solution, unpacked or in a zip (PO019 to PO023).
- Model-driven app modules and site maps are read from the `AppModules/` and `AppModuleSiteMaps/` folders of an unpacked solution and from the same elements of a zip's `customizations.xml`, not from the YAML layout; generative pages (`uxagentprojects/`) are not read yet, so a site map entry for one prints a `note:` line (PO024, PO025).
- The tables and connectors a code app depends on are read from its canvas app metadata (`CdsDependencies`) in an unpacked folder or a zip, not from the YAML layout (PO026).
- Security roles are read from the `Roles/` folder of an unpacked solution, from `customizations.xml` in a zip, and from `roles/` in the YAML layout during `analyze` and `conform` (PO032 to PO034; in `diff`, YAML `role` and `appModule` files stay uncompared); app module role maps are read from unpacked XML and zips only.
- One-to-many relationships are read from `Other/Relationships/` of an unpacked folder, a zip's `customizations.xml` and the YAML layout's `entityrelationships/` (PO035).

Copilot Studio agents are read from the `bots/` and `botcomponents/` folders of an unpacked solution or a zip, not from the YAML layout.
An agent's instructions are read from its single Custom GPT component, or, when it has none, from the `agentSettings.instructions.segments` of its `configuration.json` (the layout of Copilot Studio's new authoring UI); its tools are read from its `TaskDialog` components and, in that layout, its `McpTool` components, and its Work IQ workloads from its `IQCapability` components.
In an agent's YAML every key is read as a name, so keys that start with `@` or `#` (such as the `"@odata.id"` of a Dataverse tool's output schema) are read; only a key that is not plain text, or is empty, leaves a tool file unread.
The agent rules read agents on the standard harness, including both `TaskDialog` and `McpTool` tools and instructions from either a Custom GPT component or `configuration.json`, and print a `note:` line for any other agent or when an `McpTool` has no `authMode` (PO027 to PO031).
A Copilot Studio workspace in `.mcs.yml` form is read after `pac copilot pack` makes it a solution.

`baseline [path...] [--out <file>]` runs the same analysis and writes the findings it found to a JSON file (default `powerops-baseline.json`).
A finding matches the baseline on solution unique name, rule id, component and message, not on file, so a baseline made from an exported zip also works for the unpacked folder.
The baseline lists each finding as often as it occurs, and an entry accepts one finding, so a third identical finding is new against a baseline that lists two; a baseline written before this lists identical findings once, so run `baseline` again to accept them all.
An unreadable or invalid baseline file is a usage error (exit `2`), and `baseline` replaces each URL on stderr with a placeholder, as `analyze` does.

### Output

Markdown on stdout longer than 60,000 characters becomes an excerpt that fits in a pull request comment: the summary, then whole rows of findings, errors first, and a note on how many it left out; `--out` keeps the whole report.
In SARIF a file under the current folder has a relative URI, and one outside it (an absolute path, or one through `..`) has an absolute `file:` URI, which code scanning makes relative to the repository it checked out. Every result carries `region.startLine` (which GitHub Code Scanning requires): unpacked flow findings give the action, trigger or parameter line in the flow JSON, non-flow findings give line `1`, and `.zip` findings keep line `1` on the `.zip` archive while `logicalLocations` names the component file inside it.

A rule whose input is outside the export, such as a view or a parent permission that is not in the solution, prints a `note:` line on stderr instead of a finding, and the exit code doesn't change; at most 20 such lines are printed, as with the notes about links inside a solution, then one line gives the count of the rest and the rules they belong to, such as `note: and 7 more checks not done (PO022, PO023)`.
The `note:` lines of rules that did not check something, not the notes about links, are also all in the JSON as `notChecked` on each solution, in SARIF as `toolExecutionNotifications` (level `note`) of the run's one invocation, and in the Markdown as a `Not checked:` list under each solution.

Every finding carries a one-line `fix` and a `helpUri` to its docs page in JSON and Markdown output, and SARIF rules carry the fix as `help`.
Every JSON output carries a `schemaVersion`; the schemas are in [docs/schemas/](schemas/).

### Exit codes

Exit codes: `0` no findings at or above `--fail-on`, `1` findings at or above it, `2` usage error (bad option, missing path, no solutions found), `3` unreadable solution or internal error (set `POWEROPS_DEBUG=1` for a stack trace).

In a scanned folder, a `*.zip` that starts with the zip signature but can't be opened, or that can't be read at all, exits `3` and names the file; a readable `*.zip` without the signature (a Git LFS pointer, an empty placeholder) or with no `solution.xml` is skipped, and so is a file that vanishes during the scan.
A zip with two entries of the same name, and a flow file with a duplicate JSON key, are refused (exit `3`).

## rules

`rules [--format text|json]` lists every rule with its severity, title, fix and docs link (`--json` is the older spelling of `--format json`, and wins over `--format text`). The rules, with a page for each: [docs/rules/](rules/README.md).

## diff

### Synopsis

`diff <old> <new>` is offline and read-only.

### Options

Options:

- `--format text|json|markdown` (default `text`),
- `--out <file>`
- `--show-values` (print a changed `defaultValue` before and after, and the URLs in a change's key, name and detail, in each not-compared line and on stderr; by default a changed `defaultValue` is printed as `defaultValue added`, `defaultValue removed` or `defaultValue changed`, as current values always are, and each URL is replaced with `[redacted URL]`, as `analyze` does)
- and `--redact` (accepted and changes nothing, the default since M92; with both options, `--show-values` wins).

### What it does

It loads both solutions (with structural loading enabled) and compares:

- the solution unique name, version, managed flag and publisher,
- root components, missing dependencies, connection references, environment variables, flows and canvas apps (including YAML `canvasapps/<n>/<n>_DocumentUri/Src/*.pa.yaml` formulas, excluding `*_EditorState.pa.yaml`, folded into the canvas app's canonical digest),
- Copilot Studio agents (their instructions and Work IQ workloads) and agent tools (their action, MCP flag and mode, and for an `McpTool` of the new authoring UI also its connection reference and operation id), read as `analyze` reads them (so keys that start with `@` or `#` in an agent's YAML are read as names, and only a key that is not plain text or is empty leaves a tool file unread and its tool uncompared),
- and the eight structural component kinds: `table` (including `RibbonDiff` / `ribbondiff.yml`), `column` (type, requiredness and canonical settings), `relationship` (`type`, `referencing`, `referenced` and canonical settings), `role` (`name` and canonical settings), `rolePrivilege` (`level`), `form`, `view` and `appModule` (`siteMaps`, `pages`, `roles` and canonical settings). In the YAML layout, `role` and `appModule` files stay uncompared (`notCompared` / `uncompared`).

When a parent `table` is added or removed as a whole, its child `column`, `form` and `view` items are suppressed (`table` only, carrying the composite subtree digest); when a parent `role` is added or removed as a whole, its child `rolePrivilege` items are suppressed (`role` only, carrying the composite role + privileges digest). Duplicate case-insensitive keys within one side are rejected and recorded in `unread` (`duplicate-key`) for those eight new kinds; existing kinds keep first-wins matching.

For an agent it compares its instructions (the text of its single Custom GPT component, or of `configuration.json`'s segments when it has no such component), its tools, and its Work IQ workloads (`IQCapability` components, matched by schema name and compared by capability and access, inside the agent's change as `IQCapability <schema name>: <capability> <access> → <capability> <access>`; a workload change carries no risk label).
The logical name of an `McpTool`'s connection reference is printed when it changes.

File paths, file names, ordering (tables, columns, privileges, app-module role/site-map/page sets), flow JSON key order (except relative order within case-insensitive key collision groups, which affects simulator property lookup) and whitespace, `operationMetadataId` in an action's or a trigger's `metadata` under `properties.definition` (nested actions included; it is compared anywhere else, and in a flow of any other layout), XML attribute order, namespace-declaration placement and insignificant whitespace are not differences, so a folder and its exported zip of the same layout compare equal on structural components.
Classic workflows and business rules are compared by name, category and state only (their XAML is not read).
Environment variable current values are reported as changed, added or removed but never printed.
A canvas app whose `AppVersion` timestamp changed is reported as republished, since an edit changes the app package and the timestamp (two spellings of one instant are not a change).
A canvas app's meta XML and its source are compared apart: the source is the `Src/*.pa.yaml` files inside its `.msapp` package (or the YAML layout's `Src` folder above), and its digest is compared only when both versions hold readable source.
When only one version does, the app's formulas are not compared and that is not reported as `definition changed`: a `file` entry `CanvasApps/<app> (source)` in `uncompared` and a `canvas app '<app>' source: only the <old|new> version holds readable .pa.yaml source` line in `notCompared` say so.
When neither does and a version's metadata names a `CanvasApps/<file>.msapp` package the solution doesn't hold (canvas packages are kept out of Git by default), the same `file` entry, on the side or sides that lack the package, and a `canvas app '<app>' source: neither version holds readable .msapp source` line say so.
This coverage entry also identifies an app whose package has no source, whose declared YAML source is missing, or whose source file has an unrecognized layout. An added or removed app still has a change row. If that app lacks declared source, the coverage entry names the side that holds the app. A partial set of files supplies no source digest. Check `complete` and `notCompared` even when the exit code is zero.
An app or workflow still declared in the manifest with no matching metadata produces a `file` gap in `uncompared` for the affected side. It cannot establish an addition or removal of that app or workflow. An absent category or cloud-flow body also leaves a gap. If only one side has the body, the change reports which version lacks it. A true removal drops the declaration and the component together.
A form whose two versions differ only in `label` descriptions that the managed one leaves empty is not changed when one solution is managed and the other unmanaged: a managed export empties some of them. A label text that changed, a label emptied between two solutions of one flavour, and any other edit are still `definition changed`.

A solution exported as both flavours (`<Managed>2</Managed>` in `Solution.xml`, a folder with `_managed.xml` siblings) is compared in the flavour of its counterpart: its `_managed` files against a managed solution, its unmanaged files against an unmanaged one, and it differs from neither in the managed flag.
Two such folders are compared in both flavours, also when only one of them holds `_managed.xml` files (the other's managed flavour is then its unmanaged files): the managed flavour of `form`, `view`, `appModule`, `role` and `rolePrivilege` too, and of an added or removed `table`, whose digest covers its forms and views; a change only that flavour holds is marked `(managed variant)`; an unreadable `_managed.xml` file is reported in `unread` like any other.

A table of a segmented solution (a type 1 root component with behavior 1 or 2, an `Entity.xml` with no `EntityInfo`) is partial: its settings and columns are not compared and it gets no `missing-entity-info`, but its forms, views and ribbon are, so a form or view gained or lost is reported either way.

### Output

Some changes carry a risk label:

- `removed-component` (a managed upgrade deletes components that are no longer in the new version, [per Microsoft Learn](https://learn.microsoft.com/en-us/power-platform/alm/solution-concepts-alm); emitted for removed `table`, `column`, `relationship`, `role`, `form`, `view` and `appModule` as well as existing component kinds, and not for `rolePrivilege`),
- `flow-state` (a cloud flow was turned on or off),
- `connection-reference` and `environment-variable` (added or removed),
- `agent-tool` (an agent tool was added or removed, or its mode, whose credentials it uses, changed),
- `agent-instructions` (an agent's instructions changed; the text is never printed)
- and `same-version` (on every change when the two solutions have the same unique name, ignoring case, and equal versions, compared as `deploy plan` compares them: `deploy plan` would `skip` a zip built from the new one, so raise the version; the label belongs to the pair, so it is on every change of such a diff and a consumer may read it from any one).

When `changes` is empty and `notCompared` is non-empty, text and Markdown summarize the run as `no changes in the parts compared; <n> not compared` instead of `no changes`.
Markdown is cut at a whole row below 60,000 bytes of UTF-8, with a note on how many changes were left out, so it fits in a pull request comment; the cap holds with `--out` too (unlike `analyze --out`, which writes the whole Markdown report), so use `--format json` for the whole list; when it is cut, the changes with a risk other than `same-version` come first, and the not-compared list keeps at most 20 lines and a quarter of the room.
JSON follows [docs/schemas/diff.schema.json](schemas/diff.schema.json).
Its `schemaVersion` is 9 (`deploy plan` is at 5, `inventory` at 3, `drift` at 2, and every other output is at 1): version 2 added `agent` and `agentTool`, version 3 added `same-version`, version 4 added the eight structural component kinds, top-level `canonicalizerVersion`, `complete` (`notCompared.length === 0`), structured `unread` and `uncompared` arrays, and per-change `mode` (`semantic`, `canonical-structured` or `raw-text`) and 64-hex SHA-256 `beforeDigest` / `afterDigest` hashes, version 5 moved `canonicalizerVersion` to `2` and added the `uncompared` kind `componentFamily`, version 6 moved `canonicalizerVersion` to `3` so workflow digests encode `Workflow.ModernFlowType`, version 7 moved `canonicalizerVersion` to `4` for canonical JSON float hashing in workflows, version 8 moved `canonicalizerVersion` to `5` to preserve relative order within case-insensitive JSON key collision groups and normalize all-zero mantissas and padded/huge exponents consistently across diff and simulator (workflow digests cover `(StateCode, ModernFlowType, ClientData)` and intentionally exclude display `Name` and `Category`, which remain semantic-field diffs), and version 9 moved `canonicalizerVersion` to `6` to preserve member order of workflow action maps (`properties.definition.actions` and nested action blocks) matching `FlowSimulator`'s ready-action scheduling order while keeping data objects order-insensitive ([Versioning](schemas/README.md#versioning)).

### Exit codes

Exit codes: `0` no differences, `1` differences found, `2` usage error (bad option, missing path, or a folder that holds several solutions: pass one of them), `3` unreadable solution or internal error (set `POWEROPS_DEBUG=1` for a stack trace).

### Limits

Forms (`systemform`), views (`savedquery`), ribbons (`RibbonDiffXml`) and the remaining settings of tables, columns, relationships, roles and app modules are compared canonically only (`definition changed`), never with their XML/FetchXML content printed.
Classic workflows and business-rule XAML files are compared by name, category and state only.
It also does not compare an agent's authentication mode, recognizer, settings other than the instructions (such as the model and web search), components of a type other than topics and tools, a tool's or workload's name, description or state, or an `McpTool`'s `connectorId` (its connection reference is compared).
An empty `notCompared` (`complete: true`) therefore means every compared file and structural part was read and no uncompared folder, file or element was present, not that business-rule XAML or ignored agent settings are equal.

Remaining files, folders, uncompared `Customizations.xml` / `Other/*.xml` elements (including `WebResources/`, `PluginAssemblies/`, `AppModuleSiteMaps/`, binary `.msapp` packages, `Workflows/*.xaml`, and YAML `roles/` and `appmodules/`), unreadable or over-budget structural files (`unreadable-xml`, `missing-entity-info`, `read-budget`), duplicate structural keys (`duplicate-key`), and unreadable agent instructions or unsupported agent subcomponent kinds are reported in `notCompared` (as well as `unread` / `uncompared` in JSON, setting `complete: false`): one `note:` line on stderr per item (at most 20, then a count), and a `Not compared:` list in Markdown above the table.
The exit code doesn't change, so `no changes in the parts compared; <n> not compared` means those parts were unread or not compared, not that they are equal.
An uncompared folder, file or element that both versions hold carries a digest of its content (the files' bytes, or the canonical element and, in a zip, the web resource files it names), read within what the diff budget has left; when both digests were read the same way and differ, its `notCompared` line ends with ` (content differs)`. JSON keeps its shape: the flag is only in that line.
When comparing an unpacked XML solution or exported zip directly against a Dataverse Git YAML solution, canonical/composite digests can report `definition changed` where exported XML includes elements or child ordering that YAML omits, and YAML `roles/` and `appmodules/` stay in `uncompared`.

## manifest

### Synopsis

`manifest <path>` and `manifest <old> <new>` are offline and read-only, and write nothing, so there is no `--out`.

### Options

`--format json` prints the same facts as JSON (`--format text` is the default): `manifests` holds one entry for one path and two for a comparison, the old one first, each with `path`, `kind` (`folder` or `zip`), `digest` and `files` (empty for a zip), and `comparison` (`added`, `removed`, `changed`, `same`) is present only with two folders.
The paths are as given, and the schema is [manifest.schema.json](schemas/manifest.schema.json).
The exit codes and the stderr notes do not change.

### What it does

`diff` compares what its section lists; `manifest` is the check for the rest of a solution (web resources, plug-in assemblies, site maps, business-rule XAML, binary `.msapp` packages and exact file bytes), because it says whether any file of it differs. Because `manifest` hashes the raw file tree or zip bytes without parsing solution XML, YAML manifests or flow JSON, inputs with semantic duplicates rejected by `analyze`, `inventory`, `dlp` or `diff` still exit `0` here.

### Output

With one path it prints the inventory of an unpacked folder, or the SHA-256 of an exported `.zip`.
Give the solution's own folder (the one that holds `Other/Solution.xml`), not a folder that also holds `docs/plans/`: a report written there would change the digest it records.

```
<path>: folder, <n> files, digest <hex>
<sha256>  <path inside the folder>
...
```

For a zip the output is the first line only, `<path>: zip, digest <hex>`; the digest is the SHA-256 of the zip's bytes, the same hash `deploy plan` records for it, and the zip's entries are not listed.
The file lines are in ordinal order of their paths, which use `/` on every OS.
The digest is the SHA-256 of the lines `<sha256>  <path>` (each ended by a line feed) in that order, in lowercase hex, so one number stands for the whole folder.

A file with no zero byte is hashed with each CRLF replaced by LF, so one commit gives the same hash on a Windows checkout (CRLF with `core.autocrlf`) and a Linux one; any other file, such as an `.msapp`, is hashed as its bytes.
`.git`, `node_modules`, `bin` and `obj` folders are not entered, and a symbolic link inside is not followed: it is not listed, and a `note: <path>: a symbolic link, not read` line is printed on stderr for it.

With two paths, both must be unpacked folders.
It prints the first line of each, then `added <path>`, `removed <path>` and `changed <path>` lines (in that order of kind, each list in ordinal order), then `<n> files the same`.
`changed` means the hash differs.

### Exit codes

Exit codes: `0` for one path, or for two folders with no difference; `1` when two folders differ; `2` for a usage error: a path that does not exist, is a symbolic link or is a file that isn't a `.zip`, or a zip in the two-path form; `3` for an unreadable path, a file over a cap or more than 100,000 files.

### Limits

The read has the caps of `analyze` (100,000 files, 50 MB for a file, 256 MB in all, 100 MB for a zip).

## inventory

### Synopsis

`inventory [paths...]` lists, per solution, what it connects to and what makes it premium, offline and read-only. It takes the paths `analyze` takes (default `.`) and finds solutions the same way; the rules are not run.

### Options

- `--format text|json|markdown` (default `text`). JSON has `schemaVersion` 3 and follows [inventory.schema.json](schemas/inventory.schema.json); Markdown is one table per section, for a pull request, at most 60,000 characters, with `--out` too: a longer report stops at a whole line and ends with the totals of every section and a note to use `--format json`.
- `--out <file>` writes the report to the file instead of stdout, under the rule in [Writing files](#writing-files).
- `--show-values` prints the host of each literal HTTP endpoint, and names as written.

### Output

Per solution, in this order:

- `licenceDrivers`: the drivers that fire, from a closed set, each with what it needs, its Learn sources, the date they were checked (`verified`) and what fires it (`where`):
  - `http-action`: an `Http` or `HttpWebhook` action, or a `Request` trigger whose `kind` is `Http` ("When an HTTP request is received"). Sources: [license designation](https://learn.microsoft.com/power-apps/maker/canvas-apps/license-designation), [HTTP Webhook connector](https://learn.microsoft.com/training/modules/http-connectors/2-webhook), [Types of Power Automate licenses](https://learn.microsoft.com/power-platform/admin/power-automate-licensing/types).
  - `custom-connector`: a custom connector, in the solution or named by a missing dependency or a canvas app, or a connector id that is not declared but reads as a custom connector's (it holds `-5f` or `_5f`, or does not start with `shared_`), the same test `dlp` uses. Sources: license designation, Types of Power Automate licenses.
  - `dataverse-in-canvas-app`: a canvas app (not a custom page or a code app) with a Dataverse table or connection. Source: [Power Apps licensing FAQs](https://learn.microsoft.com/power-platform/admin/powerapps-licensing-faq).
  - `model-driven-app`: an app module. Source: Power Apps licensing FAQs.
  - `code-app`: a code app (an app of type 4). Source: [Power Apps code apps overview](https://learn.microsoft.com/power-apps/developer/code-apps/overview).
  - `desktop-flow-call`: a cloud flow action that runs a desktop flow (`RunUIFlow_V2`, or the deprecated `ExecuteDesktopUIFlow`). Sources: [Desktop flows connector](https://learn.microsoft.com/connectors/uiflow/), [Failed license check on a desktop flow run](https://learn.microsoft.com/troubleshoot/power-platform/power-automate/desktop-flows/desktop-flow-run-time-license-check), Types of Power Automate licenses.
  - `agent-flow`: a cloud flow whose `ModernFlowType` is 1, a Copilot Studio agent flow, billed in Copilot Credits. Sources: [Agent flows overview](https://learn.microsoft.com/microsoft-copilot-studio/flows-overview), [Billing rates and management](https://learn.microsoft.com/microsoft-copilot-studio/requirements-messages-management), [Agent flows FAQ](https://learn.microsoft.com/microsoft-copilot-studio/flows-faqs).
  - `ai-builder-action`: an action whose `operationId` starts with `aibuilderpredict_`, in a cloud flow or an agent flow. Sources: [End of AI Builder credits](https://learn.microsoft.com/ai-builder/endofaibcredits), [Licensing and AI Builder credits](https://learn.microsoft.com/ai-builder/credit-management), [Overview of licensing](https://learn.microsoft.com/ai-builder/administer-licensing).

  An agent flow's actions and triggers fire neither `http-action` nor `desktop-flow-call`: an agent flow needs no Power Automate licence. They are still listed in the sections below. A desktop flow action (`shared_uiflow`) in an agent flow, or in a flow of another `ModernFlowType`, puts `shared_uiflow` under `notClassified` and a `desktop flow action in agent flow '<name>' action '<action>': ...` sentence under `notRead`.
- `notClassified`: every other connector, with `tier not classified: check the connector's reference page`. PowerOps ships no connector tier list.
- `connectors`: each connector id (the last segment of the id, in lower case) with the connection references that name it and its users (flows, canvas apps, custom pages, code apps, agent tools). A flow's connectors come from its connection references and from the `inputs.host.apiId` of its actions and triggers under `/apis/`; another host path, such as the operation group `providers/Microsoft.ProcessSimple/operationGroups/aibuilder`, counts through the connection reference its `connectionName` names, and is a `notRead` sentence when none backs it. A custom connector's ids are gathered under its name. Two ids that print alike after redaction get ` (2)`, ` (3)` ... in the order of the ids before redaction, so no id repeats in `connectors` or `notClassified`.
- `customConnectors`, `httpActions` (flow, action, type and endpoint: `literal`, `variable` for flow parameters such as environment variables, or `expression`), `requestTriggers` (with their `kind`), `childFlows` (the called flow's name, or a flow not in this solution).
- `notRead`: what was not read, also printed as `note:` lines on stderr: canvas apps, model-driven apps and agents of a YAML-layout solution, a canvas app whose connections or tables can't be read, a declared canvas app (`type="300"`) without matching app metadata, a workflow declared in the solution manifest (`type="29"`) with no workflow metadata in the solution (`workflow '<id>' declared in the solution manifest has no workflow metadata in the solution, so its connectors and drivers are not reported`), a workflow whose `Category` element is absent (`workflow '<name>': its Category is absent, so its connectors and drivers are not reported`), a cloud flow whose definition is not present (`cloud flow '<name>': its definition is not present, so its connectors and body-derived drivers are not reported`), a cloud flow whose `ModernFlowType` is neither 0 nor 1 (`flow '<name>' has modern flow type <n>, which is neither a cloud flow nor a Copilot Studio agent flow and whose licensing no source states, so its drivers are not reported`), which fires no driver, a desktop flow action outside a cloud flow, and an action or trigger whose host path is outside `/apis/` with no connection reference behind it.

A missing driver doesn't mean no premium licence is needed: the text and Markdown end with a line that says so.

### Redaction

By default, URLs, GUIDs (with or without hyphens and braces) and email addresses in names become `[redacted URL]`, `[id]` and `[redacted address]`, the hosts of HTTP endpoints are not shown, and stderr is redacted as `analyze`'s is. No URL value, header, parameter value or id is read into the report at all. `--show-values` turns off the name redaction and adds the host of a literal endpoint, nothing else. The MCP tool `inventory` always redacts.

### Exit codes

`0` with a report (never `1`: it is not a check); `2` for a path that does not exist, no solution found, or a refused `--out`; `3` for an unreadable solution or flow (the message starts with the solution path, then the flow file).

## dlp

### Synopsis

`dlp [path...] --policies <file> [--environment <id>] [--format text|json] [--out <file>] [--fail-on prohibited|incomplete]` evaluates discovered solutions offline and read-only against one dated, closed-schema snapshot of the classic data policies covering an environment ([dlp-snapshot.schema.json](schemas/dlp-snapshot.schema.json)), taking the same `path` arguments as `analyze` and `inventory` (default `.`).

### Options

- `--policies <file>`: required closed-schema JSON snapshot of the target environment's data policies (`schemaVersion` 1, read up to 4 MB, UTF-8 BOM and CRLF accepted, duplicate JSON keys and unknown properties rejected).
- `--environment <id>`: optional target environment id (trimmed, case-insensitive match against the snapshot's `environment.id`). An empty value or mismatch exits `2`.
- `--format text|json` (default `text`): JSON has `schemaVersion` 1 and follows [dlp.schema.json](schemas/dlp.schema.json). `dlp` has no `--show-values` option. The MCP tool `dlp` returns this JSON, without `--out`.
- `--out <file>` writes the report to the file instead of stdout, under the rule in [Writing files](#writing-files); the snapshot file and the zips and `solution.yml` files found count as inputs.
- `--fail-on prohibited|incomplete` (default `incomplete`): the lowest overall verdict that exits `1`. With `prohibited`, an `incomplete` result exits `0`; the report still says `incomplete`.

### Output

`dlp` prints one result per evaluated resource across all discovered solutions (cloud flows, canvas apps, custom pages, code apps, Copilot Studio `agentTool` references, and unused or unreadable solution connection references) and one overall result: `permitted`, `prohibited` (blocked connector, mixed business and non-business connectors in one resource including canvas `Tables` Dataverse usage, or conflict between policies), or `incomplete` (`prohibited` > `incomplete` > `permitted`).

In text mode it prints `solution: <path> (<uniqueName>)` for each loaded solution, `<solution> <kind> '<name>' [<connectors or none>]: <result>` (with reasons in parentheses when non-permitted) for each resource, `note: <reason>` lines for solution- or snapshot-wide coverage gaps, and a final `dlp: <result> for <environment name> (policies captured <capturedAt>)` summary line. In JSON mode, `solutions` lists each discovered solution with its redacted `uniqueName` and its display `path` (relative with `/` when under the current folder, otherwise as discovered with `/` and any trailing separator trimmed — showing a YAML solution's root folder rather than `solution.yml`).

### Redaction

Policy and connector-group matching runs on raw connector ids before redaction. In stdout reports, `solutions[].uniqueName`, `solution`, `resources[].name`, `resources[].connectors[]`, connector ids inside `reasons`, and skipped symbolic-link paths pass through `inventory`'s default redaction (`[redacted URL]`, `[id]`, `[redacted address]`) after stripping control and format characters (`TextReport.Clean`); `dlp` forwards skipped-link and `notRead` notes to stderr with identical redaction and wraps stderr in URL redaction. By contrast, `environment.id`, `environment.name`, `solutions[].path`, policy `name`, and `unsupported[].kind` are stripped of control and format characters without URL/GUID redaction so callers see exact environment, path, and policy labels. The snapshot `source` string is validated on load and never printed on stdout or stderr, and snapshot parse errors omit inner exceptions and raw field values even when `POWEROPS_DEBUG=1` is set.

### Exit codes

`0` when the overall `result` is `permitted`, or `incomplete` with `--fail-on prohibited`; `1` when overall `result` is `prohibited`, or `incomplete` under the default `--fail-on incomplete` (fail-closed); `2` for usage errors (`--policies` missing, missing file or pointing to a folder, empty or mismatched `--environment`, unknown `--format` or `--fail-on`, missing `path`, no solutions found, or a refused `--out`); `3` for an unreadable or schema-invalid snapshot file or an unreadable solution or flow.

### Limits

- **Snapshot only, no age gate:** `dlp` evaluates only the supplied snapshot and does not contact a live tenant (`pac admin` is not run). Callers check `capturedAt` to decide whether the snapshot is stale.
- **Connectors a policy can't block:** Microsoft lists connectors that a classic data policy can't block, Dataverse and the Microsoft 365 standard ones among them (such as Office 365 Outlook, Office 365 Users, SharePoint, OneDrive for Business, Teams, Excel Online (Business), Approvals, Planner and Power BI) ([Connector classification](https://learn.microsoft.com/power-platform/admin/dlp-connector-classification)). `dlp` holds the 25 connector ids that page names (verified against Learn on 2026-12-02). Under `defaultGroup: "blocked"` such a connector that the policy doesn't list is read as Non-Business, not blocked. A connector the policy names in `blocked` is still blocked: the explicit entry is checked first.
- **Mistyped policy environments:** a mistyped environment id inside an `"only"` policy's `environments` list makes that policy not apply without warning. Always pass `--environment <id>` and verify snapshot inputs.
- **Fail-closed offline coverage:** whenever at least one resource or overall gap exists, covered unverified surfaces report `incomplete` rather than `permitted` (unless an applicable policy already returns `prohibited`): `enumeration` not `"complete"`, `advancedConnectorPolicies` not `"none"`, applicable policy `scope: "unknown"`, an unlisted standard connector when `defaultGroup` is `null`, an unlisted custom connector (in that policy's own verdict too), an applicable `unsupported` restriction (such as endpoint filtering or connector action rules), an unreadable connector id, a desktop flow or non-server-side workflow (outside categories 0–4) without readable cloud-flow `ClientData`, an `Http` or `HttpWebhook` flow action or trigger, a `Request` flow trigger, a declared or undeclared custom connector (unlisted custom connectors skip `policy.defaultGroup` offline because snapshots do not expose tenant URL-pattern rules vs environment-level rules), Copilot Studio agents or `agentTool` references, `notRead` items (so YAML-layout solutions always report `incomplete`), or symbolic links skipped inside a solution folder.
- **Advanced Connector Policies (ACP):** `dlp` accepts both `schemaVersion: 1` (classic Business/Non-business/Blocked connector groups; any snapshot with `advancedConnectorPolicies` set to `present` or `unknown` reports `incomplete`) and `schemaVersion: 2` (adds `acpEnforcementMode` (`none`, `mixed`, `acp-only`, `unknown`), `acpEnumeration`, `environmentGroups`, and ConnectorManagement v1.0 `acpPolicies` with `allowedConnectors`, `allowedActionsMode`, `allowedActions`, and `mcpServerBlocked`). In `mixed` mode both classic and ACP policies apply and the most restrictive result wins; custom connectors stay under classic evaluation rather than ACP allow-lists. Omitted `acpPolicies`, unenumerated `acpEnumeration`, missing `environmentGroups` for an `environment-group` policy, `unknown` scope/action modes, or unsupported ACP restrictions fail closed as `incomplete` (`DlpReport` output stays `schemaVersion: 1`).
- **Discovery skip rules (`SolutionDiscovery`):** matching `analyze` and `inventory`, symbolic links (reparse points) and inaccessible directories encountered while scanning folders are skipped without appearing in `solutions`, `bin`, `obj`, `.git`, and `node_modules` folders are ignored, folder descent stops once a solution root is found, hitting the 100,000-folder cap exits `3`, and inside a scanned folder a `.zip` without the zip signature or with no root `solution.xml` entry is skipped (whereas an unreadable/over-cap real zip exits `3`, and an explicitly named `.zip` argument is taken as given). Inspect `solutions` (`solution:` lines) to verify every expected solution was loaded.
- **Unmodeled component types:** readers inspect modeled solution components (cloud flows, canvas/custom-page/code-app metadata, agent `McpTool` references, declared custom connectors, and solution connection references); other solution components are not evaluated.

## test

`test [path] [--tests <dir>] [--format text|json|markdown] [--out <file>]` runs offline flow tests: [Flow tests](FLOW-TESTS.md).

## settings generate and settings validate

### Synopsis

`settings generate <solution> [--out <file>]` prints a `deploymentsettings.json` with the solution's environment variables and connection references, sorted by name, with empty `Value` and `ConnectionId` to fill in (stdout, or a file with `--out`).

`settings validate <solution> --settings <file> [--format text|json]` reports

- entries missing from the file,
- entries not in the solution,
- names listed more than once,
- connection references without a `ConnectionId` (it checks that a `ConnectionId` is present, not that the connection exists),
- environment variables with no value in the file and no default or current value in the solution,
- and any `"Value": ""`, which `pac solution import` rejects.

The text form ends, after its count line (or `no problems`), with `settings-hash: <hex>`: the SHA-256 (lowercase hex) of the settings file's bytes, the same bytes `deploy plan` hashes for that file, and the value a review report's `settings-hash:` line takes.
The JSON form gives the same value as `settingsSha256`, after `settings`.
Neither is printed on exit `2` or `3`.

### What it does

To keep a variable's default or current value, leave its entry out of the file (observed with `pac` 2.13.1); `settings generate` writes every variable with an empty value, so fill each one in or remove it.
Fields the solution does not need (the extras `pac` writes) are ignored.

### Exit codes

Exit codes: `0` clean, `1` problems, `2` usage error, `3` unreadable solution or invalid settings file.

## settings apply

### Synopsis

`settings apply <zip> --settings <file> [--apply --target <name>] [--format text|json]` deploys an exported solution zip with a deployment settings file through `pac`.

### Options

`--apply --target <name>` imports into the pac profile's current environment, and only when `<name>` equals that environment's friendly name; every later `pac` call is pinned to that environment's id, which is never printed.
Friendly names are not unique, so check the profile with `pac auth list` before saying yes to a target.

### What it does

Without `--apply` it is a dry run that writes nothing: it runs `settings validate`, reads pac's current environment with `pac org who`, reads each cloud flow's state there with `pac power-automate list-cloud-flows`, and prints the target environment name, whether the zip is managed, the `pac solution import` arguments (the environment id shows as `<environment id>`) and each flow as `new` (with the state the import should give it) or `exists` (with its state, which the import keeps).

The import is `pac solution import --environment <id> --path <zip> --settings-file <file>` with pac's defaults: unmanaged customisations are not overwritten, changes are not published and there is no upgrade, so components removed from the solution stay in the target.

Afterwards each flow is reported `on`, `off`, `suspended` (for example, a data policy blocks it) or `missing`.
`pac` cannot turn a flow on, so powerops does not either: a new flow comes back in its export state (on only if it was on at export and its connection references get connections), an existing flow keeps its state, and a flow stays off when the importing user does not own or have access to every connection it uses (`ConnectionAuthorizationFailed`).
A solution with a flow that was off at export therefore always exits `1`; that is by design, because the command checks that the flows are on.
A user who cannot list flows sees every flow as `new` before and `missing` after.

The import turns the solution's flows off and on again while it runs, so a running flow is briefly interrupted.

### Output

When the import fails, the report holds pac's exit code if one was returned. Raw tool output stays private. If the runner loses the result, check import history before deciding whether to try again.
In text mode with `--apply`, the first line is the target environment, printed before the import starts; with `--format json` that line goes to stderr and the report ([docs/schemas/settings-apply.schema.json](schemas/settings-apply.schema.json)) is written at the end.

### Exit codes

Exit codes:

- `0` dry run done or every flow on,
- `1` validate problems or a flow not on,
- `2` usage error (bad option, path not found, a folder instead of a zip, `--apply` without `--target` or the reverse, or a `--target` that does not match),
- `3` `pac` not found, not signed in, a failed or timed-out import, `pac` output it cannot read, or an unreadable solution or settings file.

### Limits

It can take up to an hour (powerops waits 60 minutes): run it in the background or with a long command timeout; stopping powerops does not stop an import already running in the environment.
The flow check makes two `pac` reads per flow, and a read slower than 30 seconds ends the run with exit `3`.
There is no rollback: on a failure, fix the cause and run again.

### Agents

Agents: run the dry run freely against an environment the user named (it reads pac's current environment and its flows), as one plain command with literal words where the gate's hooks are on, and show the user the target line. `--apply` is the person's own command: it checks no review, so no deployment yes covers it for an agent, and with the hooks on the gate blocks an agent's call to it.

## drift

### Synopsis

`drift --solution <name> --env <env or file> --env <env or file> [--env ...] [--save <dir>] [--format text|json|markdown] [--out <file>]` compares one solution across two or more environments and reports where they differ.

### Options

An `--env` is an environment (an id or URL, as `pac` takes it) or a snapshot file (a path that ends in `.json`, or an existing file), so live and saved environments can be mixed.
A value with a `/` or `\` that is neither a URL nor an existing file is refused, because it would reach `pac` as an environment name; give the environment's id or URL.

`--save <dir>` writes `<solution>.<environment name>.json` for each live environment, after every read has succeeded.
It creates the folder, overwrites a file of the same name, and replaces every character outside letters, digits, `-`, `_`, `.` and space in the name with `-`.
Snapshot files you pass in are not written again.
A later run can compare the saved files offline.

With `--save`, one live environment is enough: it writes that environment's snapshot and reports only the checks that run on one environment (unmanaged layers, unbound connection references, components that are also in another solution), so `no drift` then means those checks found no drift, not that anything was compared.

### What it does

It compares the version, the components, unmanaged layers on a managed solution's components, environment variable values, connection reference connectors and bindings, and cloud flow states.
Each environment is compared with the first.

Each difference is an item with a kind.

These kinds are drift and make the exit code `1`:

- `solution-missing` (installed in one environment of a pair and not the other; nothing else is compared for that pair),
- `version`,
- `component-missing`,
- `component-extra`,
- `agent-missing` (an agent that only one environment of a pair holds),
- `unmanaged-layer`,
- `variable-missing`,
- `variable-value`,
- `reference-missing`,
- `reference-connector`,
- `reference-unbound`,
- `flow-missing`
- and `flow-state`.

Four kinds are information only and are marked `(info)`:

- `managed` (the managed flags differ; Dev unmanaged and Test managed is the normal route),
- `agent-published` (the same agent is published in one environment of a pair and not in the other),
- `layers-not-read`
- and `also-in-solution`.

`also-in-solution` gives one item for each component of the solution and each other solution in the same environment that holds it, and the report names that other solution by its unique name.
A component can sit in two solutions on purpose, so this never changes the exit code.
Only other solutions that are unmanaged and visible are looked at, and the system solutions are left out.
A saved snapshot holds none of these items, so they appear for a live environment only.

A flow that is off in every environment is not drift.
A flow, variable or reference that is missing is reported once under its own kind, not again as a component.

Tables (type 1), canvas apps (300), model-driven apps (80) with their sitemaps (62), environment variables (380 and 381) and connection references get new ids when they are imported, and a global choice (9) was seen to get a new one on a first managed import (trial 3, 2026-11-11), so they are compared by name through their own kinds or not at all, and only other components are compared by id.
A global choice is not compared at all, so one that is missing from the target gives no item, only the `notCompared` line.
App settings get new ids too: type 10087 is left out by id only when a snapshot has no type names (a version-1 file), and with names an app setting is recognized by its definition name (see below).

`unmanaged-layer`, `reference-unbound` and `also-in-solution` are checked in every environment, the first one included.
Connection ids are not compared, because a connection belongs to one environment.
Default values of environment variables are not compared either.

A variable whose value differs by design makes every run exit `1`, and there is no option to accept it; with JSON output, filter `items` by `kind`.
Right after an import with a deployment settings file, a variable whose value the file sets shows as `variable-value` against an environment the file didn't set it in, so `drift` exits `1` for it.
Check each such item against the settings file.
That's the settings file at work, not a change to undo.

What a run does not compare is listed in the JSON's `notCompared`, as `note:` lines on stderr and as a `Not compared:` list in the Markdown:

- a line when only one environment was read, or when no environment has the solution installed together with the first;
- each type above that is left out by id and compared under no kind of its own (1, 9, 62, 80 and 300, and 10087 in a pair where one side has no type names) when a compared environment holds one, which is most runs;
- each kind left out by name (below);
- each environment compared with the first by number and id because it or the first has no type names;
- each environment with agents or agent components the read did not return;
- and each managed environment whose layers were not read, which is also a `layers-not-read` item.

The exit code doesn't change.

Types of 10000 and above are defined per environment, so the same kind of component can have another type number in each, and an imported agent and its components get new ids.
A live read of a solution that holds a component of type 10000 or above that is not one of its connection references therefore also reads the environment's component definitions (read 9, `solutioncomponentdefinition`: the type number and its name).
When the solution holds an agent (a component whose definition is named `bot`) it also reads its agents (read 10, `bot`: schema name and whether `publishedon` is set), and when it holds agent components (`botcomponent`) it reads those (read 11, `botcomponent`: schema name).
Each is one read of one page, 5,000 rows at most, and a solution that holds none of these components makes none of them, so its cost and the role it needs are as before.

When both environments of a pair hold names (a live read, or a snapshot file of version 2), a component of type 10000 or above is matched by its definition name and its schema name, or by its id when it has no schema name, ignoring case, and its subject reads `<name or type number> <schema name or id>`; two components that share a number but have different definition names never match.
Agents are compared as agents, by schema name, and a `bot` component that has a schema name is not compared as a component: an agent that only one environment holds is `agent-missing`, and one published in only one is `agent-published`.
An agent component that only one environment holds is `component-missing` or `component-extra` named `botcomponent <schema name>`.

The kinds whose ids can change on import are left out by name and counted, not compared: `appsetting`, `bot_botcomponent` and every `botcomponent_*` link table (`botcomponent_connectionreference` included), each with a line `component type <name> not compared: its ids can change on import, so it is counted, not compared by id (<position> <environment>: <count>, ...)` that counts it in every environment of the pairs compared by name.
The app setting and the agent's connection reference link were seen to get new ids; the other link tables are left out because Microsoft Learn lists them as the agent component's link tables, and their ids were not observed to change.
A setting definition (`settingdefinition`) is counted the same way in a pair compared by name, with the line `component type settingdefinition not compared: Microsoft may own a setting's definition in the target, so a solution can list it in one environment and not another; counted (<position> <environment>: <count>, ...)`.
After a first managed import a solution's setting definition was seen listed in Dev and not in Test, where Microsoft's own managed definition exists (trial 3), so a custom setting definition missing from the target now shows only in the count.
In a pair compared by number it is compared by number and id.
A component of any other kind whose ids change shows as drift.

A pair where one side has no names (a snapshot file of version 1) is compared as before, by type number and id, with type 10087 left out by id, and when that pair still compares a component of type 10000 or above (other than 10087 and the connection references) the report says `<position> <environment>: compared with the first by type number and id, because it or the first has no type names (a snapshot from an older powerops), so agents were not compared`.
An agent or agent component that the read did not return (the account may not see it) is compared by id, and the report says `<position> <environment>: <n> agent(s) or agent component(s) were not returned by the read (the account may not see them), so they were compared by id`.
A name read from the environment is compared and printed, never put into a query.
These three reads have not run against a tenant yet.

`drift` only reads.
For each live environment it runs `pac org who --environment <env>` for the friendly name and the environment URL, asks `az account get-access-token` for a token for that URL, then sends Web API GET requests with FetchXML.
It does not parse `pac env fetch`, because Microsoft Learn documents no output format for it.
The token is held in memory and sent only in the `Authorization` header.
It is never printed or saved, and neither is the URL. powerops sends the token only to documented Dataverse hosts (`*.dynamics.com`, `*.crm.microsoftdynamics.us`, `*.crm.appsplatform.us`, `*.crm.dynamics.cn`); an environment URL on any other host exits `2` before a token is requested.

Prerequisites: `pac` signed in (`pac auth create`), and the Azure CLI on `PATH` and signed in with `az login`.
If `az` is installed elsewhere, add its folder to `PATH`, for example `fish_add_path <folder>` or your shell's equivalent.
The two sign-ins can be different accounts: `pac org who` runs as the pac profile, and the rows are read as the `az` account.
An environment in a different tenant from the `az` sign-in is not supported.

The reading account needs to be able to read the solution, solution component, workflow, environment variable and connection reference tables; the minimum security role was not tested.
Read 9 also needs read on `solutioncomponentdefinition`, for which Microsoft Learn gives no source.
Reads 10 and 11 need read on `bot` and `botcomponent` at organization level, which System Administrator and System Customizer have (*Secure your Copilot Studio projects*), while Environment Maker reads only its own agents: an agent another maker owns is then not returned, and is compared by id with a not-compared line, or shows as `agent-missing` when only one side returns it, and the side that did not return it also shows its `bot <id>` component as `component-missing` or `component-extra`, because that component is compared by id.
In CI, `drift` needs an `az` sign-in beside `pac`'s.

### Output

Output names an environment by its position (`1`, `2`, ...) and its friendly name, because friendly names are not unique.

The snapshot of a live environment where the solution is installed is written at version 2 of the file format, also when no type names were read (its `name` and `schemaName` fields are then null and `agents` is empty); where the solution is not installed it is written at version 1, as before.
Version-1 files still load.
A powerops from before this change refuses a version-2 file with exit `3`, so compare saved files with the version that wrote them or a later one.

Values are never printed.
A snapshot file holds a SHA-256 of each variable's current value, never the value.
A hash hides a value from a reader, but not from someone who guesses a short or known value, so keep reports and snapshot files in private folders and private CI artifacts.
Friendly names are printed and saved, which is another reason.
`layers not read` appears for a managed solution whose layer reads were skipped (see the cost below).

When a call fails, the message names the `--env` by position and the read.
The CLI keeps the operation and status code where available. It withholds the raw responses from `pac`, `az` and the Web API on both output streams because they can contain private values.

JSON follows [docs/schemas/drift.schema.json](schemas/drift.schema.json), and snapshot files follow [docs/schemas/snapshot.schema.json](schemas/snapshot.schema.json).

### Exit codes

Exit codes:

- `0` no drift,
- `1` drift,
- `2` usage error (no `--solution` or a name that is not a solution unique name, fewer than two `--env` without `--save`, an `--env` ending in `.json` with no file, an `--env` with a path separator that is neither a URL nor an existing file, `--save` naming a file or used with no live environment, a snapshot for another solution, two environments that would be saved to the same file name, a solution installed in none of the environments, or an environment URL on a host that is not a documented Dataverse host),
- `3` a `pac` or `az` call or a Web API read failed, timed out or returned output it cannot read, `pac` or `az` not found, or an unreadable snapshot file.

### Limits

Each live environment costs one `pac` call, one `az` call and five Web API reads, each with a 30 second limit, plus one more read for every 50 components of the solution to find `also-in-solution` items.
A read returns one page of at most 5,000 rows, so those extra reads number at most 100; a solution with that many components was not tested.
A solution that holds a component of type 10000 or above that is not a connection reference costs one more read (the definitions), and one more for each of the agents and the agent components when it holds any.

The default solution is left out by its friendly name, in the two spellings Microsoft Learn uses, so an environment that stores another name for it shows the default solution as an `also-in-solution` item.

For a managed solution it also makes one layer read per component that is a table, flow, canvas app, environment variable definition or connection reference (the layer table takes one component per query; about 0.4 s each in the capture), to find unmanaged layers; other component types are not checked for layers.
More than 50 such components skip the layer reads, and the report says `layers-not-read`.
A read returns one page of at most 5,000 rows; more than that exits `3`.

Tested with `pac` 2.13.1 and Azure CLI 2.90.0 on Linux, live on 2026-10-22 against an unmanaged and a managed install in two test environments in the maintainer's tenant, with an account whose role covered the reads; the minimum role for the reads was not tested.
A live run on Windows 11 was reported working on 2026-10-30 (`pac` 2.14.1, Azure CLI 2.91.0) and has not been repeated.

### Agents

Agents: run `drift` only against environments the user named in the session.

## deploy plan

### Synopsis

`deploy plan <folder> --target <environment> [--save <plan file>] [--planned-by agent|person|action] [--format text|json|markdown] [--out <file>]` says, before anything is imported, what importing the exported solution zips in `<folder>` into the target would do.

### Options

`--target` is an environment (an id or URL, as `pac` takes it and as `drift`'s `--env`); it is never printed, and the report names the target by its friendly name.

When `--save` names a file whose folder is not `<folder>` (one folder up, a subfolder or elsewhere), `deploy plan` prints `warning: the plan file is not saved in the deploy folder; deploy apply reads the zips and settings files from the plan file's own folder` on stderr and still writes the file; stdout, the plan file, its hash and the exit code are the same as without the line.
It warns because `deploy apply` would not find the zips beside a plan file saved elsewhere.
The folders are compared as text, so two spellings of one folder through a link may warn.

`--save <file>` writes the JSON report to a file whatever `--format` is, so one run gives the Markdown for the PR and the plan file.

`--planned-by` puts `agent`, `person` or `action` in the JSON's `plannedBy` (null without it): who made the plan, as the caller says.
The MCP tool `deploy_plan` sets `agent` and the Action sets `action`.
Nothing checks it, it is not a hash input, and `deploy apply` doesn't read it.

### What it does

It reads the target and writes nothing to it; its only file writes are `--out` and `--save`, and a temp folder for the unpack of a zip that a review links by its deploy-hash (below), which it deletes.

Every file directly in the folder (not in subfolders) whose name ends in `.zip`, in any case, is one solution.
Beside a zip, `<zip name without .zip>.settings.json` (the exact name, at most 1 MB) is its deployment settings file in `pac`'s format, as in `settings validate`.
A zip or settings file name may hold only letters, digits, `.`, `_` and `-`.

The target is read the way `drift` reads it (one `pac org who`, one `az` token and the same Web API reads for each solution in the folder, except the read of components that are also in another solution, which `deploy plan` does not make; for each other solution a zip depends on, only whether it is installed and its version), so the same limits apply: documented Dataverse hosts only, 5,000 rows per read and no raw external diagnostics on either output stream.
Its target read takes none of the type-name, agent and agent-component reads of `drift`, so its target snapshots, and the plan hashes made from them, are unchanged by them.

The account needs read on every table those reads touch, including the table of each component whose layers are read: in a live run, a role without `prvReadCanvasApp` got no layer rows for a canvas app instead of an error, and the plan exited `3` with "no layer rows".
[The example's setup](examples/README.md#the-plan-apps-role-in-test) lists a read-only role that worked in a live run.

The plan lists the solutions in import order: a topological sort on each zip's dependencies on the other zips in the folder (from its `<MissingDependencies>`; ties in name order).
Each solution gets an action: `install` (not installed in the target), `upgrade` (the zip's version is higher) or `skip` (the same or a lower version, as `pac solution import --skip-lower-version`).
Versions must have four numeric parts.

For an install or upgrade it checks the settings file with `settings validate`; a zip with no settings file is checked as if the file were `{}`, so a connection reference, or a variable with no default or current value, is a problem, because `pac solution import` binds references only from a settings file.
It also checks the dependencies and gives each cloud flow's expected state after the import (`settings apply`'s prediction, against the flow's state in the target).

Every finding is an item with a kind and a severity.

These block the plan (exit `1`):

- `cycle` (a dependency cycle among the zips),
- `missing-dependency` (a required solution that is neither installed in the target nor earlier in the order),
- `managed-conflict` (a managed zip over an unmanaged install, or the other way round, for any action),
- `settings`,
- `table-identity-unknown` (the managed upgrade cannot account for every table by name),
- and `layers-not-read` (the upgrade lacks complete evidence for the mapped layers).

These are warnings:

- `dependency-not-checked` (a `<Required>` that names no solution),
- `deletes`,
- `unmanaged-layer`
- and `agent`.

The informational items are `tables-checked`, `components-not-checked`, `same-version-differs` and `stays`.

An `agent` item names each Copilot Studio agent (by its schema name) in a zip whose action is `install` or `upgrade`; a skipped zip gives none.
The import may leave the agent published in the target: one live run did, and Learn describes publishing as a separate step (*Export and import agents using solutions*, read 2026-11-09).
So a plan that forbids a published agent there should not be imported until the person has said yes to that and the plan is amended.
The item does not block, and the summary line then reads `plan ok, but the import holds <n> Copilot Studio agent(s) it may leave published` instead of `plan ok`.
Deployment plans use `schemaVersion` 5. Regenerate older plans and review them again before using `deploy apply`.

The deletion check applies to the upgrade of a managed zip.
It names the cloud flows, environment variables and connection references of the target's solution that the zip no longer has, which the upgrade deletes.

For a managed upgrade, a verified target map links each installed table ID to one full table root and a unique schema name. The planner compares those names with the ZIP without regard to case. For example, replacing A and B with A and C gives a `deletes` warning naming B. The `tables-checked` item counts compared tables and missing names. An equal count alone cannot prove that the same tables remain.

**Current live limitation.** The live reader supplies component IDs. Its table-name mapping has yet to be qualified against full and segmented solutions. A managed upgrade with installed tables therefore blocks with `table-identity-unknown`. Unresolved or segmented roots also block. A reported count difference is only a warning. A deleted table loses its data. There is no flag to supply a trusted name map or override a blocked plan. First installs, skips and unmanaged updates do not require this comparison.

Canvas apps retain a count-only check. A `components-not-checked` item identifies the limitation, including the possibility of a same-count replacement. Other unmodelled component types remain listed as unchecked.

`unmanaged-layer` names components of a managed target solution that have an unmanaged layer, which the import does not override; the live read reads the layers of a managed target solution the way `drift` does (one read for each of its components that is a table, flow, canvas app, environment variable definition or connection reference).
More than 50 such components causes the reader to skip all layer reads for that solution. This and any incomplete mapped layer result block an upgrade with `layers-not-read`.

`same-version-differs` applies to a `skip` whose version equals the installed version, compared as numbers; a lower version gets no such item.
It names each cloud flow (by id; other workflows are not compared), environment variable (by schema name, ignoring case) and connection reference (by logical name, ignoring case) that only the zip or only the target's solution has.
It comes from what the plan already reads, so it costs no extra read, it does not block, and it does not change the plan hash.
It sees only which of these exist: it cannot see a changed flow action, a renamed flow, a changed value or connector, or any other component type, so no item does not mean that the zip equals the target.
To import a zip that did change, raise its version: the plan then gives an `upgrade`.

`stays` applies to an unmanaged zip whose action is `upgrade` over a solution installed unmanaged in the target.
It names each cloud flow or other workflow (by name, else `29 <id>`), environment variable (by schema name, ignoring case) and connection reference (by logical name, ignoring case) of the target's solution that the zip does not have, the set a managed upgrade would list as `deletes`, with the message `An unmanaged import does not delete this from the target; the zip does not have it.`
An unmanaged zip over a managed install gets none, because that import fails and `managed-conflict` blocks it.
It comes from the read the plan already makes, so it costs no extra read, it does not block, it leaves the summary line at `plan ok` and it does not change the plan hash.
It covers only these three kinds: tables, canvas apps and every other component type the zip dropped also stay in the target and are not listed, so no `stays` item does not mean that the target matches the zip.
That an unmanaged import deletes nothing is documented, not observed in a tenant: Learn's *Upgrade or update a solution* and *Solution concepts* (read 2026-11-12) say that only an upgrade deletes the components a new version lacks.
Learn does not say whether the solution's own component list keeps the component after the import, so the item says only that the import does not delete it from the target.

`deploy plan` first checks advisory report coverage. It also checks the [release requirements](#release-checks) before recording a review digest. A diagnostic preview can succeed without that digest. A guarded import cannot.
It looks for `docs/plans` in the deploy folder and then in each folder above it, no further than the folder that holds `.git`, and takes the first it finds as the repository's.
It checks only the zips the plan imports; a zip the plan skips is not imported, so it gets no line.

For each ZIP to be imported, the planner looks for a single folder that covers it. Its `plan.md` must have a valid sign-off (status `signed-off`, `implementing` or `done`, with the `signed-off-hash` that `powerops plan sign-off` wrote for the current body), and its `verify.md` and `security-solution.md`

- both exist,
- both have `state: ready`,
- both carry the plan's current hash as `plan-hash:`,
- neither lists an open High finding,
- each is linked to the zip ([plan status](#plan-and-skills) reads the same lines),
- and both record the zip's settings file as their `settings-hash:` (below).

A report lists an open High finding when, under its `### High` heading (up to the next `##` or `###` heading, and outside fenced code blocks), a `####` entry's first `- Resolution:` line doesn't start with one of the closing words `fixed`, `resolved`, `answered`, `accepted`, `closed`, `withdrawn`, `kept` or `done` (in any case, with a trailing `.`, `,`, `:`, `;` or `)` ignored).
An entry with no such line, an empty one, or any other first word (such as `open`, `reopened` or `not done`) is open; a report with no `### High` heading lists none.

A report is linked when its `solution-hash:` is the zip's SHA-256, or when its `deploy-hash:` is the zip's SHA-256 and its `solution-hash:` equals the digest of a fresh `pac solution unpack` of that zip.
A `verify.md` of one plan and a `security-solution.md` of another make no cover.

A report's `settings-hash:` (its eighth header line) must be the SHA-256 of the settings file the deployment imports with the zip, `<zip name without .zip>.settings.json`, the value `settings validate` prints.
`none`, or no `settings-hash:` line (a report written before the line existed), covers only a zip with no settings file, and `unknown` covers none.

The sentence is either `no verify.md or security-solution.md under docs/plans records this zip's SHA-256 as its deploy-hash or its solution-hash`, or, when a report of some plan folder does record it, `docs/plans/<name>: ` for the first such folder in name order, then what is wrong with its plan and its reports, joined with `; `:

- first, `plan.md has no valid sign-off (<reason>)`, where the reason is `could not be read`, `malformed header`, `status draft`, `status approved`, `signed without the tool` or `changed since sign-off`,
- `<file> is missing`,
- `<file> records another deploy-hash and solution-hash`,
- `<file> records this zip as its deploy-hash, but the zip's unpack could not be checked: <failure>`,
- `<file>'s solution-hash is not the digest of this zip's unpack, so it reviewed another folder`,
- `<file> has no state` or `<file> is <state>` (such as `blocked`),
- `<file> was not written for the current plan`,
- `<file> is ready but lists <n> open High findings` (`1 open High finding` for one),
- and last, for an otherwise ready report, `<file> has no settings-hash line, but this deployment imports a settings file`, `<file> reviewed no settings file, but this deployment imports one`, `<file>'s settings-hash is not the SHA-256 of this deployment's settings file` or `<file> records a settings-hash, but this deployment imports no settings file`.

With no such `docs/plans` it says nothing about reports, and when that folder can't be read it prints `warning: docs/plans could not be read, so the zips were not matched with review reports`.
Advisory coverage alone cannot establish that a check ran. The planner picks the first covering folder in ordinal name order and checks its release evidence. It warns for missing or invalid evidence in a repository with plans. It records a null digest on failure and leaves the planning exit code unchanged.

For a zip that no report records, it also prints `note: <zip>: ...` lines as evidence, never as a cover.
For each ready report whose `input:` (a folder or a zip under the repository root) is of a solution with the zip's unique name and still has the digest the report recorded, one note says `docs/plans/<name>: reviewed '<input>' (digest current); diff against the zip: <n> changes besides the managed flag; business-rule XAML compared by name, category and state only; this is evidence, not a link` (reviews of one input share a note, which names up to three plan folders and then `and <m> more`; `; diff could not read <m> parts` follows when `diff` left a part unread, and `; <k> parts not compared` follows when `diff` left parts uncompared).

When no such input is current but ready reports of that solution name an input that changed since, one line says `<c> ready reports under docs/plans reviewed this solution, each in an input that changed since the review; none was compared with the zip`.
An input that is missing, is or passes through a symbolic link, leaves the repository or can't be read gives no note and no error.
A note shows that the reviewed input is unchanged and how many changes `diff` finds between it and the zip; it does not show that the zip equals the input in anything `diff` compares only canonically (or by metadata only, such as business-rule XAML) or does not compare, and it does not make the review cover the zip.

`deploy apply` prints the warning lines, not the notes ([deploy apply](#deploy-apply)).
The MCP tool `deploy_plan` returns the lines with the JSON, and the Action's job log shows them; the PR comment does not.

The unpack runs only for a zip that some `verify.md` or `security-solution.md` records as its `deploy-hash:`, once for each such zip: `pac solution unpack --zipfile <zip> --folder <folder> --packagetype Managed` (`Unmanaged` for a zip that isn't managed), with a timeout of 120 seconds, into a new folder under the system temp folder.
That temp folder is the only thing it writes, and it is deleted afterwards.
`pac`'s own output is never printed, because it holds full paths.

The `<failure>` is one of

- `pac was not found`,
- `pac solution unpack timed out`,
- `pac solution unpack exited <code>`,
- `the unpacked folder could not be read` (also when the unpack holds no file)
- or `no time was left to unpack it` (in `deploy gate`, when 10 seconds or less of its deadline were left).

For a zip whose covering plan folder links both reports through their deploy-hash, `deploy plan` also prints `note: <zip>: docs/plans/<name>: both reports record this zip's SHA-256 as their deploy-hash, and the digest of its pac solution unpack is their solution-hash`.

A report is written for the managed zip's unpack when the review request names the zip and the unpack folder ([HANDOFF step 3](HANDOFF.md#the-steps)): the role records the zip's digest from `powerops manifest <zip>` as its `deploy-hash:` and the folder's digest as its `solution-hash:`.
Both roles also record, as `settings-hash:`, the hash `settings validate` prints for the settings file the request names, or `none` when it names none.

A zip that changed after the review has another SHA-256, so no `deploy-hash:` matches it and no unpack is run.
A digest that differs although the folder is the zip's unpack comes from another `pac` version, another operating system (not checked), or another unpack option (`--localize`, `--map`, `--sourceLoc`, or what a skill adds).

To recover, unpack again into a new or emptied folder with exactly the command above and the `pac` version that runs `deploy plan` (in the Action, the runner's), and run both roles again.
Failing that, review the zip itself (both roles with the zip as the current solution: its `solution-hash:` is the zip's SHA-256, and a role can't read files inside a zip, so those reports mark roles, tables, forms and views as not verified), or leave the import to the person's own `deploy apply`, which warns.

### Output

The plan has a hash (SHA-256, lowercase hex) over its inputs: the target's environment id, each zip's bytes, each settings file's bytes (a change of line ending is a change), each target snapshot, table coverage and identity digest, each ZIP’s review digest or its absence, and the installed version of each dependency read from the target.
The same inputs give the same hash.
The hash covers these inputs. The planner regenerates the findings on each run.
Each ZIP input has `tableCoverage` set to `not-required`, `complete` or `unknown`. Only `complete` carries a non-null `tableIdentitySha256`. That digest binds the environment, solution, exact installed snapshot and sorted root identities. No table map is stored in the plan. The existing `snapshotSha256` and drift snapshot format are unchanged.

Each ZIP also has a `reviewSha256`. A digest binds the policy version, selected plan folder, exact signed plan and report bytes, ZIP, settings or explicit absence and the fresh action. A skip or a ZIP without eligible evidence has `null`. The plan hash binds this to the target and other inputs. The hash domain is `powerops deploy plan 3`.

The plan file holds the tool version (`tool`), the hash, the target's friendly name, and `inputs`: for each zip the SHA-256 of the zip, of its settings file and of the target snapshot, and the dependency versions, so a later step can say which input changed.
It holds no environment id or URL, no folder path, no connection id and no variable value.

The Markdown report stops at whole rows before 60,000 characters and says how many rows it left out.
JSON follows [docs/schemas/deploy-plan.schema.json](schemas/deploy-plan.schema.json).

### Exit codes

Exit codes:

- `0` plan ok,
- `1` blocked (the report and the plan file are still written),
- `2` usage error (no folder, no zip, a file name outside the rule, a symbolic link, two zip names that differ only in case, two zips with the same unique name, a settings file with no zip of that exact name, no `--target`, an `--out` or `--save` that names a folder, an `--out` and `--save` that name the same file, or a URL on a host that is not a documented Dataverse host),
- `3` an unreadable zip, settings file, version or flow id, a failed, timed-out or unreadable `pac`, `az` or Web API read, or `pac` or `az` not found.

### Limits

A block is a rule of the plan, not of `pac`: when one is wrong for your case, fix the input, or import with `pac` directly, outside PowerOps.
The plan has no waiver.

### Agents

Agents: run `deploy plan` only against environments the user named in the session, and show the user the plan before asking for approval.

## deploy apply

### Synopsis

`deploy apply <plan file> --target <environment> [--apply] [--require-reviews] [--github-run <text>] [--format text|json] [--out <file>]` imports a reviewed plan.
The plan file is the one `deploy plan --save` wrote; its folder is the deploy folder, so the zips and settings files are read from there.
Without `--apply` it is a dry run that writes nothing but the temp folder of the review check's unpack (below).

### Options

`--target` is the environment's id or URL, as `pac --environment` takes it.
The plan file's `target` is the environment's display name, which `--target` doesn't take: when the read of the target fails on that name, one more error line says so.

### Release checks

Use `--require-reviews` on the dry run and the import. The MCP tool `deploy_apply`, `deploy gate`, and the [Action](GITHUB-ACTION.md) require this policy. The same rule applies when the CLI receives `--github-run` or a form approval. The manual CLI path without those options is unguarded. Only a person can choose it. Its warnings and caller-provided approval carry no verification guarantee.

1. Before review and sign-off, include exactly one section like this in each solution plan. Copy the contents without the code fence. Keep these names, order and plain list formatting.

   ```markdown
   ## Release checks

   - analyze: required
   - test: required
   - diff: required
   - manifest: required
   - settings validate: required
   - comparison with the plan: required
   - live checks: operator (owner checks the target before promotion)
   ```

2. Use `required` for all checks you need. A signed `not applicable (reason)` is allowed for `test` only without cloud flows, `diff` only on first install and `settings validate` only without a settings file. Only `live checks` can be assigned to the operator. Record the reason. The owner must handle deferred checks separately. No exception counts as a pass.
3. Obtain a fresh plan review and valid sign-off. The signed plan must say `review: done`. Keep `review.md`, `verify.md` and `security-solution.md` beside `plan.md` under `docs/plans/<name>/`. The first three lines of each report give `plan-hash`, `model` and `fresh-context: yes` in order. The hash must match the signed body. The other two reports continue with `state: ready`, `input`, `solution-hash`, `deploy-hash` and `settings-hash` in order. Use a repository-relative input with forward slashes. The CLI reads its digest again and refuses skipped links in the reviewed folder or fresh unpack. A direct ZIP review can use `deploy-hash: unknown`. A reviewed unpack requires the exact ZIP hash and a matching fresh unpack. For settings, supply the deployed file's SHA-256 or the literal `none`. Keep the reviewed input available.
4. In `verify.md` write `## Checks` with the same ordered rows. A required result must be exactly `done`. For the policy above the first six outcomes must be `done`. The last may say `- live checks: not verified (assigned to the owner)`. For an allowed inapplicable check, use `not applicable (reason)`. An unverified required check always blocks.
5. In `security-solution.md` write `## Coverage` with all ten SE entries and eight points in the [security role's order and wording](../skills/powerops-review-security/SKILL.md#review). Use one plain row per item, such as `- SE:06 encryption: evidence encryption control documented in the plan’s Data section`. Each needs concrete evidence with its location, `finding S1` pointing to a resolved finding, or `not applicable (reason)`. Missing or unverified coverage blocks. A direct ZIP review cannot substitute for checks that need unpacked files.
6. Finish every report with `## Findings`, then `### High`, `### Medium` and `### Low` in order. Write `No findings.` for an empty severity. Otherwise use the role's numbered title and four plain rows for area, finding, suggested fix and resolution. Keep IDs unique. Open High findings and ambiguous sections block. Open Medium and Low findings remain visible to the reviewer. Fenced examples supply no evidence.
7. Regenerate the saved preview **after** review, with the exact ZIP and settings beside it. The CLI analyzes the ZIP again with no baseline, at the error threshold. Any error or unchecked part blocks guarded promotion. Settings validation and the fresh target comparison still apply. Compare every `reviewSha256` for imports and review the target, hash, actions and warnings before giving approval.

A dry run imports nothing. On a missing or changed requirement, the guarded command returns `refused` with exit 1 and no approval receipt. It recomputes the imports, checks the recorded actions against them and verifies the same review digests. A plan containing only genuine skips needs no review. The hook rejects an attempted import of a skipped ZIP. A change during a multi-ZIP import stops subsequent dispatch. Inspect the target before any recovery. There is no rollback or automatic retry.

For migration, start from the solution plan, add the release checks, obtain a new review and sign-off and rerun both roles. Regenerate any pre-v5 preview. Repeat review after an input change. A byte change to a report, including line endings, needs a new preview and approval. Do not copy a digest from another preview. The CLI checks recorded outcomes and reruns analysis. It cannot establish authorship, prove the reported model identity or repeat an operator’s live checks.

### What it does

It refuses before reading the target when the plan file is blocked or was made by another powerops version (exit `1`); the version is what `powerops --version` prints, which for a build from a clone includes its commit, so a build of another commit counts as another version.
Then it plans again against the target with `deploy plan`'s code, and exits `2` when the target's friendly name is not the plan's, and refuses (exit `1`, nothing imported) when the new plan's hash or any recorded input differs, naming the first input that changed, or when the new plan is blocked.

Otherwise the dry run lists what it would import, and the Copilot Studio agents in those zips, and with `--apply` it runs `pac solution import` for each `install` or `upgrade` in plan order (`--settings-file` when the zip has one, `--stage-and-upgrade` for the upgrade of a managed zip), hashing each file again just before its import.
When every solution is a `skip`, nothing is imported, and the report says `imported` with the message `Nothing was imported: every solution was skipped.`: nothing changed.

It stops at the first failed import and names the solutions already imported: there is no rollback.
A timeout or lost runner response leaves the row `unknown` and exits `3`. A nonzero import exit leaves it `failed`. Both may have changed the environment. Check import history before any retry.
It can take up to an hour (powerops waits 60 minutes for each import): a client's shell tool may stop waiting for a foreground command sooner (Claude Code's Bash tool waits at most 10 minutes by default, and 2 when no timeout is passed; *Tools reference*, read 2026-11-11), so run it in the background or with a long command timeout and wait for its exit.

The read must identify a nonempty environment ID and match any explicitly requested ID before a token is requested. A second read after import must return the same ID and one snapshot per requested solution. An incomplete, duplicated or unrelated set leaves the `after` values null and exits `3`. A complete snapshot can explicitly show that a solution is missing, which exits `1`.

Once every import went through (`ok`), it reads the target again, once, also when the plan has no flows; a run that imported nothing, or stopped at a failed or timed-out import, reads the target no more.
That is the full read `deploy plan` makes (each solution's components, flows, environment variables and connection references, up to 50 layer reads per managed solution, and each dependency), so a plan with no flows pays for it too, and when it fails the imports stand and the run exits `3` with status `imported` and a message that starts `The imports succeeded. Reading the target again failed`.

From that read each imported solution's row gets `after`, and the run exits `1` with status `imported` when the target doesn't hold the solution or shows another version than the zip's (compared as four numbers, so `1.0.0.0` equals `1.0.0.00`), one sentence per solution in plan order: `pac reported success, but the target shows <solution> not installed; check the solution's import history.` or `... shows <solution> at version <v>; ...`, where `<v>` is `unknown` for a version that is not four numeric parts.
`managed` is reported, not compared.
That `pac solution import` can exit `0` after a failed import is reported by practitioners, not documented; and that a completed import, or a staged upgrade, leaves the solution at the zip's version was not yet observed in a tenant: Learn says an upgrade brings the solution to the latest version, but states no version (*Upgrade or update a solution*, read 2026-11-12).
So a mismatch is a prompt to [check the solution history](RECOVERY.md#check-the-solution-history): where that claim is wrong, the error is a false exit `1` after an import that stands, never a false exit `0`.

The same read gives each planned cloud flow's state; exit `1` when a flow is not in the state the plan expected.
With both a version mismatch and a flow off, the message is the version sentence and the flow rows still show each state.

It also reads the agents of every solution whose import went through (`ok`), once, also when the plan has no flows and after a later import failed: reads of the Dataverse `bot` table by schema name (one per 50 distinct names), with its own `pac org who` (which must name the environment imported into) and `az` token.
Each agent is `found`, `missing` or `not-read`, and a found one has `publishedOn`, which says only that the row's `publishedon` is set (*Agent (bot) table/entity reference*, read 2026-11-09).

`missing` means no row came back, which also happens when the reading account can't see that agent: Environment Maker sees only the agents it owns or that are shared with it (*Secure your Copilot Studio projects*, read 2026-11-09).
This read has run against a tenant once ([trial 3](../maintainers/plans/m89-apply-report/decisions.md#evidence), an agent `found`), so `missing` is still a prompt to check in Copilot Studio, not proof.
Nothing is read before the import, so for an upgrade, or an agent the target already held, `publishedOn: true` doesn't show what the import did.

`agentsReadAt` in the report is the UTC time at which this read returned, null when no agent came back `found` or `missing`; when it is set, the text report adds a `note:` line with it.
An agent can still become published after this read: in one run ([trial 3](../maintainers/plans/m89-apply-report/decisions.md#evidence)) its row read published 40 seconds after the import ended, though Learn says to publish an imported agent before sharing it (*Export and import agents using solutions*, read 2026-11-11).
Check in Copilot Studio, or run `drift` between the source environment and the target, which reports `agent-published` while the agent is published in only one.

`not-read` means the read failed (a `warning: the agent read-back failed: ...` line is on stderr) or the name is not one powerops sends (letters, digits and underscores, at most 100 characters).
An agent of a solution whose import timed out is not read.
The agent read changes no `status`, `message`, solution row or exit code.

### Output

The report omits the target ID, target URL, connection IDs, setting values and raw tool diagnostics. External tool output is withheld on both streams. If `--out` becomes unsafe after dispatch, the command exits `3` and prints only the ordered import states and recovery guidance in the error. It leaves the private report out of the log.

The report also records how the run came about, as its caller reports it.
`executor` is `action` with `--github-run`, `mcp` for the MCP tool `deploy_apply`, else `cli`.
`approval` is null for a dry run or guarded refusal. For an authorized `--apply` it is `form` when the MCP form was answered, `action` with the `--github-run` text as its `receipt`, else `cli`.
`appliedAt` is the UTC time at which an `--apply` run passed its checks and started importing, and null for a dry run or a refusal.

These fields are claims, not proof: none names who approved, and `--github-run` is whatever the caller passes (1 to 500 characters, with no control, format, separator or private-use character; anything else exits `2`), so a report alone can't tell the Action from someone who typed the flag.
The Action passes its repository, run, attempt and GitHub environment; an auditor opens that run, where GitHub records who approved the job.
A guarded refusal returns `approval: null`. Read `status` and `appliedAt` to see whether an import started.
A local `--apply` records `cli`, and nothing checks who ran it or whether anyone said yes.

Each solution row ends with `after`: null unless its import is `ok` and the read after the imports ran, else `installed`, `version` (null when it is not four numeric parts, so no other text from the target reaches the report) and `managed` as the target showed them.
The text report puts `  after: <version> (managed)`, `(unmanaged)`, or `  after: not installed` under that row's line, with `version not read` or `managed not read` for a null value.

JSON follows [docs/schemas/deploy-apply.schema.json](schemas/deploy-apply.schema.json).

### Exit codes

Exit codes: `0` applied (or a dry run that would apply), `1` refused, a flow not as expected, or an imported solution the target doesn't show at the zip's version, `2` usage error or a `--target` mismatch, `3` an unreadable plan file, zip or settings file, a failed `pac`, `az` or Web API call (the read after good imports included), a file changed before its import, or a failed import.

### Agents

Agents: run `deploy apply` without `--apply` freely against an environment the user named, as one plain command with literal words where the gate's hooks are on.
The yes to an import is held in two places an agent can't answer for: the form of the MCP tool `deploy_apply` with `apply: true`, where the user types the environment's name (interactive clients only), and the Action's apply job in a GitHub environment with required reviewers ([the Action](GITHUB-ACTION.md)).
Call the tool with `apply: true` only after the user said yes to that environment in the session.
A local `deploy apply --apply` passes no form, and the yes before it is held nowhere and enforced by nothing: an agent runs it only with `--require-reviews`, after the user said yes to that environment in the session.
That yes is one per deployment: one saved plan file to one target, covering its import and the plan's named steps there. `settings apply --apply` is not in it: it checks no review, so it stays the person's own command. The yes ends once they are done.
A declined, cancelled or failed form ends an earlier yes, and so do a refusal, a re-planned or changed plan file, a changed plan hash (the `signed-off-hash` of the PowerOps plan behind the build) and a blocked report: the agent says so and asks again, and never imports if the user says they declined.
Without both review reports the import stays the person's own command.
The gate's message to a blocked agent names the same routes, and the tool's refusal of a declined, cancelled or failed form tells the agent to ask again.

## deploy gate

### Synopsis

`deploy gate <plan file>` is the command that a `PreToolUse` hook of Claude Code or Codex runs before Microsoft's import tools and PowerOps's own apply commands.
It reads the hook's JSON on stdin (UTF-8, at most 1 MB), writes nothing to stdout, and exits `0` or `2` only, because a hook blocks only on `2`.
It never imports anything and never writes a file.

### What it does

A call that is not an import (any tool but `Bash`, `Monitor`, `PowerShell` and the MCP tools named `mcp__<server>__solution_import`, `__pages_upload`, `__pages_upload-code-site` (Codex: `__pages_upload_code_site`), `__copilot_publish`, `__model_genpage_upload` and `__app-management_install-application-package` (Codex: `__app_management_install_application_package`), and a shell command with no import in it) exits `0` without reading the plan or the target.
The five MCP tools other than `solution_import` are always blocked, without reading their arguments, the plan or the target.
No plan check covers them or the shell routes below, so with the hooks on the user runs such a command, or turns the hooks off for that step after saying yes to it.

For an import it allows the call only when all of these hold:

- the call is pac's MCP `solution_import`, or one plain `pac solution import` that is the whole Bash command (no `;`, `&&`, `||`, `&`, `|`, newline or parentheses around it), with a literal absolute `--path`, an `--environment` that is an id or the https URL of a Dataverse host (no user info, port or path), and optionally `--settings-file` and `--stage-and-upgrade`.
  The options that change only how `pac` waits (`--async`, `--max-async-wait-time`) and `2>&1` are allowed; any other option, a variable, a wildcard, a relative path, a network path or any other redirection blocks.
  In the MCP form every argument is a string, `--async` is `"true"` or `"false"`, a path holds only letters, digits and `/ \ : . _ - ~`, and an unknown key blocks;
- the dry run of `deploy apply` passes with the call's `--environment` as `--target`: the plan file is readable, not blocked and made by this version, the target has the plan's friendly name, and the hash of the zips, settings files, target and dependencies is the plan's, and each zip the plan imports is covered by both review reports of one plan folder, as `deploy apply --require-reviews` checks it (the block then reads `the dry run did not pass: no review covers <zip>: ...`, after the `warning:` lines);
- the call's zip is the plan's first import (the same bytes), with the settings file of that step (the same bytes, or none when the step has none), and `--stage-and-upgrade` exactly when the step stages and upgrades.
  Both files must be regular files, and they are hashed again just before the gate allows the call: a file that changed during the dry run blocks.

Everything else blocks:

- another zip,
- a later or skipped zip,
- another environment (Dev when the plan is for Test),
- a plan of skips only,
- and the routes that cannot be checked:
  - model-apps' `solution-settings.js import`,
  - power-pages' `import-solution` and `deploy-pipeline`,
  - create-site's template import,
  - `pac pipeline deploy` (the gate cannot bind a pipeline stage to the reviewed ZIP and target),
  - `pac package deploy`,
  - `pac solution upgrade`,
  - `pac pcf push`,
  - `pac application install`,
  - `pac code push`,
  - `pac catalog install`,
  - `pac app-management install-application-package` (also pac's MCP `app-management_install-application-package`),
  - `pa app push` (also run through `npx`, with or without its options, from `node_modules/.bin`, or as a `.cmd` shim, or led by `NAME=value` words such as `PA_CLI_ORIGIN=plugin/claude-code`, and the retired `power-apps push`),
  - `pac pages upload`, `pac pages upload-code-site` and `pac pages migrate-datamodel` (also as `pac powerpages` or `pac paportal`, and every `migrate-datamodel` form, its status check too),
  - `pac model genpage upload`,
  - `pac copilot push`,
  - `pac copilot publish`,
  - `pac copilot init` (with or without `--environment`),
  - `manage-agent.bundle.js push` and `publish` (the `copilot-studio` plugin's `manage-agent` skill; its other verbs pass when they are the word after the script, and any other call to the bundle is unreadable),
  - `msagent agent deploy` and `msagent agent package upload` (the preview Copilot Studio CLI; with any options before or between the words, published or not, to any deployment, Dev included, its help too, and as `msagent.exe` or with a path; a msagent call that isn't the route is unreadable when a word isn't literal and plain, holding a variable, a backtick, a `~`, a wildcard, a `^` or `#`, a `~` after its first character, or a leading `@`, when a redirection isn't plain, or when a `(` follows it or a `)` precedes it; in PowerShell only the route's text blocks),
  - `Import-CrmSolution`,
  - `pac plugin push`, `pac data import`, `pac solution delete`, `pac solution publish` and `pac connector create`, counted in any command segment that names `pac` (or `Microsoft.PowerApps.CLI` or `Microsoft.PowerApps.CLI.Tool`, which `dnx` runs as pac), holds a non-literal word inside the write subcommand or before it (`$CMD`, `${P}c`, after `$(...)`, `env $P ...`, `if $P ...`, `if true; then $P ...`, `strace $P ...`; except plain `$VAR` option values right after a literal option flag or inline `-o="$ORG"` on `sf`, `docker`, `git` or `gh`, excluding execution/config flags on `git`/`docker` as listed in `docs/HANDOFF.md`, with attached dynamic `-flag` tokens rejected and `git`/`gh` also requiring the write phrase inside one word), or launches an eval wrapper (`sh`, `bash`, `eval`, `watch`, ...) with `$` or backtick expansion or an unknown wrapper option before it in that segment;
  - the same pac write words also block across segments when the command defines a function or alias with `pac`/dynamic words, runs a built command word (`$P $A` or behind an unknown wrapper option), or passes an open pipeline feeding the eval wrapper (scoped per command list, and failing closed when `#`, `<<`, backslash-newline line continuations, `case` or `esac` also appear before it alongside `|`, while unambiguous literal no-ops like `sh -c 'true'` or `sh -c ':'` with no leading variables/wrappers, input redirection or substitution skip only that coarse prefix heuristic and still block on a genuine open pipe such as `echo "$X" | BASH_ENV=/dev/stdin bash -c 'true'`),
  - those same write words also block when a command runs a quoted command or backtick substitution naming an eval wrapper (`"$(eval ...)"`, `"$(sh -c ...)"`, `"$(... | sh)"`, `"$(bash -s)"`, or `"$(env -S ...)"`; inspected strictly inside `$(...)` and backtick spans so outer path segments like `.../scripts/bash/...` are ignored) alongside another expansion, pipeline, redirection, `eval`, `env -S`, or `-s` flag, or passes a non-literal, dynamic, or input-redirected (`<<<`, `< <(...)`, or attached `x<<<"$X"`, excluding literal `/dev/null`) `-c` script to an eval wrapper while `$`/backticks and a write word appear in the command,
  - by contrast, `sh script.sh` on a file written earlier, literal `-c` scripts such as `sh -c 'true' "$FILE"` or `sh -c 'true' </dev/null`, closed earlier pipelines such as `git log | head; sh -c 'true'; ...`, literal `-c 'printenv X'` reading only from env, and standalone single-quoted display-only `cat <<'DELIM'` heredocs with no trailing non-whitespace command, redirection, pipeline or pac-write, import or apply marker stay open (while heredoc bodies in all other commands are scanned as command text), alongside `cd ~/pac && sf data import`, `sf -o "$ORG" data import tree`, `sh -c 'true'; git log -S 'plan sign-off' -- scripts/bash "$FILE"`, `echo 'solution delete notes' | sh -c 'cat'`, and `docker plugin push "$TAG"`; note that the gate inspects the command's text, so commands whose `pac` or `powerops` write words are built entirely at run time with no write word in the command text such as `$P $S $D` or `... | base64 -d | sh` are outside text-based scanning,
  - any command that names the Dataverse message `DeleteAndPromote`, or the Web API actions `UninstallSolution` (routed like `pac solution delete`), `PublishAllXml` or `PublishXml` (routed like `pac solution publish`), also percent-encoded once or twice (`Import%53olution`, `Delete%2541ndPromote`),
  - an agent's `powerops plan sign-off`, which records the person's sign-off,
  - any import in PowerShell, where `+` between strings, backticks and parentheses are joined first (`& ('p'+'ac') solution list`),
  - an agent's `powerops settings apply --apply`, which checks no review,
  - `powerops deploy apply --apply` without `--require-reviews`,
  - a `pac solution import`, a guarded `deploy apply` or a dry run that is not the whole command, such as `cp evil.zip a.zip; pac solution import ...` or `powerops deploy apply ... | tee out.txt`, because the other command could change the zip, the plan or the reviews,
  - a command that runs `sh`, `bash`, `eval`, `xargs`, `env`, `sudo`, `pwsh`, an interpreter (`python`, `python2`, `python3`, `python2.<n>`, `python3.<n>`, `py`, `perl`, `ruby`, `php`, `lua`, `deno`, `bun`, `bunx`, `nodejs`, `tsx`, `ts-node`, `osascript`, `node` outside a recognized `solution-settings.js` or `manage-agent.bundle.js` call, or `npx` outside a recognized `pa` or `power-apps` call; case-insensitive with `.exe` ignored, and `.cmd` ignored on `npx`, also behind a leading wrapper such as `env python3` or `timeout 10 python3.12` or inside a double-quoted `$(...)` or `` `...` `` command substitution) or another program that runs a command, when its text names `pac` anywhere or holds an import or a route, including quoted, backslash-escaped or backtick-quoted comma-separated argument lists (with an optional `[` or `(` after the comma) such as `["pac","solution","import"]`, `["powerops","deploy","apply"]`, `["powerops","plan","sign-off"]` and `["pa","app","push"]` (`sh -c 'pac org who'`, `echo solution list | xargs pac`),
  - a command that holds an import or a route the gate cannot read, found after quotes, backslashes and brace groups are joined as the shell would join them, so `sol""ution`, `p\ac` and `{imp,}ort` hide nothing (`sh -c`, `eval`, a variable, or a mention such as `grep "pac solution import" docs` or `git commit -m "... pa app push"` or `git commit -m "... msagent agent deploy"`, or one that names the bundle, such as `ls scripts/manage-agent.bundle.js`, or a call holding an import or route marker led by other `NAME=value` words, or `dotnet run -- deploy apply ...`, a dry run with a variable such as `powerops deploy apply "$PLAN" --target <id>`, or `git commit -m "... deploy apply"`),
  - and a Bash command with a `$'...'` word that holds an escape.

The gate passes `powerops deploy apply --apply --require-reviews` only as one plain `powerops` command with literal words, options the command has, no value after either switch, no option twice and no redirection but `2>&1` or `>&2`, and the program word literal too (`~/.dotnet/tools/powerops` blocks whatever it runs). It passes plain dry runs of `deploy apply` and `settings apply` (no `--apply`) without reading the plan, in a Bash or Monitor command, not in PowerShell. Both must be the whole command.

A plan-file argument that starts with `-` blocks too.
The gate has no help: `-h`, `/h`, `--help`, `-?` and `/?`, with or without a plan file, write one `error: deploy gate has no help` line and exit `2`, because help would exit `0` and let the call through.

The check has a deadline of 300 seconds; past it the gate blocks.
An exception blocks too, so a failure never lets a call through.

### Output

Each block writes `error: deploy gate: ...` lines on stderr and ends with one line that says what to do next.
A block after the dry run passed (not a zip of the plan, another zip first, a skipped zip, a settings file or `--stage-and-upgrade` that differs, a file that changed during the check) also writes one `warning: deploy gate: <solution>: ...` line for each `agent` item of the fresh plan, between the reasons and that last line.
A block before the dry run passed has no plan, and a plan that imports nothing has no agent item, so neither has the line.
A call the gate lets through shows nothing.
The environment value, folder paths and the command text are never printed.

### Exit codes

The exit codes are `0` allowed and `2` blocked, for every other outcome.

### Limits

The gate blocks the routes it knows: a new pac command or MCP tool that installs, imports, uploads or publishes passes until the gate gets a route for it.
For agents, it doesn't see Apply in the Copilot Studio extension for VS Code, the Copilot Studio MCP server's `manage_agents` and `manage_workflows`, FlowAgent's `copy_flow`, `publish_flow` and `update_flow`, or the Power BI Authoring MCP server, so those pass, and it has no route for `pa app share`, `pa connection create`, `pa app add data-source`, `pac copilot quarantine` or `pac copilot merge-translation`, or for the commands and MCP tools of pac's preview groups, which pass ([Hand-off](HANDOFF.md#gate-microsofts-imports)).
It has no route for msagent's writes other than `agent deploy` and `agent package upload`, such as `agent delete`, `agent share` and `unshare`, `deployment delete` with the option that also deletes the cloud agent, the `deployment connection` writes and the `agent eval` writes, so those pass; the Hand-off page lists them.
In the PowerShell tool the gate blocks only the text of the msagent route: msagent's other calls pass there, while every `pac` call blocks.

With the hooks on, the gate blocks an agent's own `powerops settings apply --apply` and a `powerops deploy apply --apply` without `--require-reviews`; it sees only the agent's hooked tool calls, not the person's terminal, the MCP tool `deploy_apply` (which always checks the reviews) or the Action.
A pass of an import shows that the call matches the plan file at the given path and the live target.
It is not a record that anyone reviewed that file, and it is not the user's yes to the import.

## conform

```text
powerops conform <plan> <solution> [--settings <file>] [--flowtests <dir>] [--format text|json|markdown] [--out <file>] [--require-signed-off]
```

Supply a plan folder or its plan.md and one unpacked XML solution, exported zip, YAML solution root or solution.yml. For `signed-off`, `implementing` and `done`, a missing, malformed or mismatched body hash yields High C001 before the solution is read. The optional sign-off requirement also checks the date, lifecycle status, review status and contract syntax.

Place one top-level fenced JSON block in the plan body, after the closing frontmatter fence, with at most three leading spaces. A contract fence inside an HTML comment or blockquote is invalid. An example inside a longer code fence is ignored. Property names are case-sensitive. Unknown properties, duplicate keys, nulls, duplicate blocks and contracts above 128 KiB are invalid. A minimal contract contains only schemaVersion set to 1. This is a draft placeholder. A comparison requires a solution name or version, an explicit restriction on extra flows or roles, or at least one component, variable or flow-test requirement. Empty lists, permission to include extras and optional variables without a vault rule impose no requirements on their own. A placeholder stays incomplete even after signing.

For example, save `{"schemaVersion":1,"solution":{"uniqueName":"PowerOpsSeed"}}` in `contract.json`. For the unsigned demo above, run `powerops plan log docs/plans/demo --contract contract.json` and repeat the comparison with the sample solution. A match establishes only its unique name. Check `status`, `findings` and `notChecked` in MCP results too. A returned report can contain incomplete work.

```powerops-contract
{
  "schemaVersion": 1,
  "solution": { "uniqueName": "ServiceDesk", "version": "1.2.0.0", "allowExtraFlows": false },
  "tables": [{ "logicalName": "svc_ticket", "columns": [{ "logicalName": "svc_notes", "secured": true, "audited": true }] }],
  "roles": [{ "name": "Reviewer", "privileges": [{ "table": "svc_ticket", "rights": ["Read"], "maxDepth": "Local" }] }],
  "apps": [{ "uniqueName": "svc_Desk", "allowedRoles": ["Reviewer"] }],
  "flows": [{ "name": "Notify reviewer", "state": "on", "maxTriggerScope": "Local", "requiredConnectionReferences": ["svc_Mail"] }],
  "canvasApps": [{ "name": "svc_Queue", "allowedHosts": ["queue.example"] }],
  "environmentVariables": [{ "schemaName": "svc_MailSecret", "required": true, "vaultOnly": true }],
  "flowTests": [{ "flow": "Notify reviewer", "requiredCases": ["notify-open-ticket"] }]
}
```

- Listed components must exist. Unlisted flows and roles are permitted unless the solution sets `allowExtraFlows` or `allowExtraRoles` to false. Within a role, `allowExtraPrivileges` defaults to false. Within an app, `allowExtraRoles` defaults to false. Role maps accept names and IDs. A role name must resolve to one definition ignoring case. Use a unique role ID in an app map to distinguish same-named roles. Plan authoring can replace a GUID with its `id-` token. Conflicting definitions for one ID, a name that could refer to a different ID, and app map entries with no ID leave the affected check under `notChecked`. An exported role definition without a required ID still fails input validation. A matching managed and unmanaged file pair counts as one source.
- A privilege specifies either an explicit `name` or a table and standard `rights`. Depth increases from Basic to Local, Deep and Global. Flow `triggerScope` checks exact scope and `maxTriggerScope` caps it. Each accepts a depth name or integer 1 through 4. Contracted flows default to `allowDirectConnections: false`.
- A column with `audited: true` requires auditing on both the table and the column. An unavailable flag appears under `notChecked`.
- Canvas host lists apply to package metadata and literal HTTP or HTTPS URLs in formulas. They compare complete host names ignoring case. A `forbiddenHosts` match or a host outside a supplied `allowedHosts` list is a finding. Missing package host evidence is inconclusive unless `allowUnknownPackageHosts` is true for a known app.
- A vault-only variable requires a solution definition. Its exported type, when present, must be Secret. Each nonempty default, current or deployment settings value must be a Key Vault secret resource ID or vault secret URL. Reports redact literal values. A required setting must have a value. Omitting `--settings` leaves the settings check under `notChecked`.
- Flow test coverage checks the declared flow and paths relative to `--flowtests`. The optional `file` selects one relative filename. Each required case is a filename with or without the `.flowtest.json` suffix. Run `powerops test` to execute the behavioral assertions.
- Exit 0 means every contracted check passed. Exit 1 includes findings and incomplete evidence. JSON lists unavailable checks under `notChecked`, including a missing contract or missing input needed for a check. Exit 2 indicates usage or output refusal. Exit 3 indicates unreadable input or an internal error.

## plan and skills

### Synopsis

Plans live in `docs/plans/<name>/plan.md`, with a header between `---` lines (`status`, `review`, `signed-off`, `signed-off-hash`, `environment`, `depth` and `supersedes`).

```sh
powerops plan init <path> [--title <text>] [--environment <env>] [--depth quick|standard|deep] [--contract <json-file>] [--force]
powerops plan log <plan> [--round <round>] --question <text> --answer <text> --by person|agent [--note <text>]
powerops plan log <plan> --contract <json-file>
powerops plan sign-off --preview <plan>
powerops plan status                  # check every docs/plans/*/plan.md under . (offline, read-only; add --format json for machine output; --json is the older spelling, and wins over --format text)
powerops plan sign-off docs/plans/site-visits   # write status, date and body hash into the header
powerops plan facts                   # environment and solution names as JSON; read-only, needs pac signed in, prints names only
powerops skills install               # copy the agent skills into .claude/skills/ and/or .agents/skills/ (--agent claude|codex|gemini|copilot, --force to overwrite)
```

What the planning skills do, and how to install them as a plugin: [Planning skills](USE-WITH-AGENTS.md#planning-skills).

### What it does

Use `plan init` to create a draft with review `none` and a decision journal. Replacing the plan requires `--force`. An existing journal is preserved. `plan log` appends a decision under Log or replaces the contract. Reopen a signed plan as a draft and remove `signed-off-hash` before using `plan init --force` or replacing its contract. Authoring scrubs URLs, GUIDs and emails. Sign-off preview prints the current SHA-256, readiness, contract, steps, settings and write journal counts without editing files. A sole `None` or `- None` under either question heading counts as zero. The status report's `next` action, command, reason and blockers describe the next planning or build step.

On Linux, concurrent `plan init`, `plan log` and `plan sign-off` writers use an exclusive lock on the local plan directory. Use the same tool build for every writer. If the directory cannot be locked, the change is refused. Avoid editing or moving the folder during the operation. Other editors can ignore the lock. See [concurrent editing](solutions/plan-conformance.md#concurrent-editing-from-an-isolated-linux-process).

`plan status` takes a repo folder (the default is `.`), a plan folder or a `plan.md`.
A standalone plan folder can be anywhere. When a repository also contains `docs/plans`, discovery checks the plans there. Pass the root plan file explicitly to check it.
A target under `docs/plans/<name>` must contain its own `plan.md`. A missing file in that folder produces a diagnostic and exit 1. A repository search with no plans exits 0. In JSON mode both print an empty list and send the diagnostic to stderr.

The `next` field suggests a step. A draft with no unresolved checks or questions needs approval before a review. An approved plan needs a current review or an explicit skip before the tool suggests sign-off. A stale review on a signed plan calls for reopening the draft, removing the old sign-off date and hash, and seeking approval again. A person decides how to address open High findings. Status guidance leaves the sign-off command's warning behavior unchanged.

When a plan declares a contract, the suggested conformance command includes any required settings and flow-test inputs. It checks coverage only. Run `powerops test` separately to execute assertions. A completed report pair needs ready reports bound to the current plan and the same checked build with zero open High findings. This status does not authorize deployment.

`plan status` checks the header, that a signed-off plan still matches its recorded hash, that the review is done (with `review.md`) or skipped, and that no file in the plan folder holds a URL, GUID, email or personal environment name, the default name of a Developer environment (`Jane Doe's Environment` or `Jane Doe's (1) environment`; the lower-case form is caught on an `environment:` line; in prose, a lower-case word before `'s` is not read as a name; add `<!-- plan-status: allow -->` to a line to allow it).
The name is never printed.

`plan sign-off` refuses unless `status` is `approved`, the review is done or skipped, and the scan is clean; it edits only the header.
On success it also prints, on stderr, the report warnings `plan status` gives for the folder (a stale or hashless `review.md`, a stale `verify.md` or `security-solution.md`, an unknown state), and `review.md lists <n> open High findings: only a person accepts one` (`1 open High finding` for one) when `review.md` lists an open High finding (the rule of [deploy plan](#deploy-plan)), and still exits `0`; `plan status` gives no such warning.
When `Screens` names anything, it also refuses until the last `prototype:` line under `## Log` in `decisions.md` is one of three:
a person's pass, `approved mockups/prototype.html (<why>) (answered by: person)`, with a file and a map that pass the sketch checks, and no judge verdict or option files needed (an option the line names as `(option <letter>: <why>)` must exist and pass);
an approval without that mark, `approved mockups/prototype.html`, with a file that passes the sketch checks beside at least three options (`mockups/option-*.html`) that pass them and differ, one of which the line names as `(option <letter>: <why>)`;
or `skipped (<reason>)` ending `(answered by: person)`.
This gate is the same at every depth: the three options and the judge loop are what `powerops-plan` does by default under `standard` and `deep`, not a sign-off rule, and its `main` mode under `quick` writes one `prototype.html` for the person to pass.
The sketch checks are text checks: the file is never rendered, and a problem names its rule and line, never the matched text.
`prototype.html` is at most 163,840 bytes and an option at most 61,440.
Inline `svg` is allowed, but no `script`, `foreignObject`, `image`, `a`, `style`, `animate`, `set`, `animateMotion` or `animateTransform` inside it; `href` and `xlink:href` start with `#`, and no attribute value holds `url(`.
Each `data-screen` sits in a frame: the element itself when its class holds `frame`, else its parent element, and the frame's class holds `frame` and one of `desktop`, `phone`, `browser` or `report`; each frame holds exactly one element with `data-lead` and at most one `btn primary` button.
No hex colour appears in a CSS declaration outside a `:root` block, in the `style` element or a `style` attribute (selectors and SVG presentation attributes don't count).
An option holds exactly one `data-screen` and no `data-state`.
In `prototype.html` the limit of 1 to 8 screens counts distinct names, every `data-state` names a screen of the file with `data-for`, and each screen name has the four states; beside it, `mockups/prototype.map.md` names every screen, and `mockups/prototype.judge.md` holds a last `judge:` line (`fresh context` or `self-judged`), a last `sketch-hash:` equal to the SHA-256 of `prototype.html` with CRLF made LF, and a last `verdict:` line of exactly `at baseline` or `not at baseline`; anything else is "no current judge verdict".
Sign-off refuses an approval without the person's mark that has no current judge verdict, one judged `not at baseline` (under a person's pass, a stale `not at baseline` verdict too) unless the `prototype:` line holds `(below baseline: <why>)` and ends `(answered by: person)`, and a `self-judged` one unless the line ends `(answered by: person)`; on success it prints the self-judged warning.
With no judge file, a skip or a plan with no `prototype:` line yet has no "no current judge verdict" problem.
The hash binds the verdict to the file it judged; it proves nothing about how the judge reached it.
These checks run only on a `draft` or `approved` plan, so a plan signed off before them is not rechecked.
An approved plan whose sketches predate them gets their problems as warnings and is refused at sign-off: its route is a new options run, or the person's `prototype: skipped (sketched before the baseline) (answered by: person)`.
`plan status` shows the same prototype problems as warnings on a `draft` or `approved` plan, warns when an `approved` line is not marked `(answered by: person)`, and warns on a `self-judged` verdict.

### Output

The text line of a plan reads `<path>: <status>, review <review>, <n> open questions, <m> admin questions`, and when a `signed-off`, `implementing` or `done` plan fails its sign-off check, `<status>` on the text line is marked `<status> (not valid: changed since sign-off)` or `<status> (not valid: signed without the tool)`. The JSON keeps `status` as the header's word, `signedOff` as the header's date (saying nothing about validity), and adds `signOff` (`valid`, `none`, `changed`, `without-tool` or `unread`), along with `openQuestions` and `adminQuestions`, each counting the list items under its own heading (`## Open questions`, `## Questions for your admin`).

`plan status` also lists the reports in each plan folder: `review.md`, `security-solution.md` and `verify.md`, in that order, when present.
In the JSON, `reports` holds one entry for each, with `file`, `state`, `stale`, `input`, `solutionHash`, `solutionStale` and `openHigh`, and is empty when there is none.
The text output prints one line for each: `report <file>: state <state>, stale (plan) <true|false|null>` (the line of `review.md` has no `state` when the file has no `state:` line), and for `security-solution.md` and `verify.md` also `, input '<path>'` (or `, input null`), `, solution-hash <value>` and `, stale (solution) <true|false|unknown>`.

`state` is the value of the `state:` line in the report's first six lines, or null when there is none (`review.md` has none).
`input` and `solutionHash` come from the `input:` and `solution-hash:` lines in the same six lines of the two solution reports, and are null for `review.md`.

`input` is the path of the solution the report read, without a trailing `/`, when the value is a relative path: 1 to 260 characters after one trailing `/` is dropped, with `/` between names, no control character, no `:` or `\`, not starting with `/`, and no empty, `.` or `..` name; otherwise it is null, and a present `input:` line that is not such a path adds the warning `<file> has an input: line that is not a relative path`, so a report written before these lines existed, whose `input:` was free text, warns on every run.

`solutionHash` is the digest from `powerops manifest` when the `solution-hash:` value is exactly 64 lowercase hex characters, and `unknown` otherwise (no line, a malformed value, a report written before the line existed, or a file that was not read), without a warning.

`stale` is true when the report's `plan-hash:` differs from the plan body's hash: the plan body changed since the report was written.
It is null when the report or the plan has no hash.

`solutionStale` says whether the solution changed since the report was written.
`plan status` reads the solution that `input` names, under the repository root (the folder that holds `docs/plans/<name>/`, whatever the current folder), by `manifest`'s rules (the digest of an unpacked folder, the SHA-256 of a `.zip`), and compares the digest with `solutionHash`.
`solutionStale` is true when they differ, which adds the warning `<file> was written for a different version of the solution in '<input>' (stale solution)`, and false when they match.

It is null (`unknown` in the text) when nothing was compared:

- always for `review.md`;
- with no warning when `input` is null or `solutionHash` is `unknown`, as for a report written before these lines existed, or when the solution is not there, as for a build output a clone doesn't hold;
- and with a warning that says why when the plan folder is not in `docs/plans`, a name on the way to the solution is a symbolic link, a link was skipped inside the solution, or the solution can't be read (a file that isn't a `.zip`, over one of `manifest`'s caps, or, on Windows, a name such as `CON` or one that ends in `.` or a space, which is not opened).

`input` is matched as written, so on Linux its case must match the folder's; only line endings are evened out, as in `manifest`, and each solution is read once per plan.
As `manifest` says, the solution's own folder is the one to name: a folder that also holds the plan folder gets a new digest whenever a report is written there.

A `state` other than `ready`, `blocked`, `failed` or `dropped`, and a stale report of either kind, each add a warning.
Neither is a violation, so neither changes the exit code.
A report that is a link, binary or over 1 MB keeps the warning it had and shows null for `state`, `stale`, `input` and `solutionStale`, and `unknown` for `solutionHash` (null for `review.md`).

`plan status` also lists the plan's write journal, `writes.md`, where `powerops-implement` adds a table row for each tenant write it attempts.
In the JSON, `writes` is null when the folder has none, and otherwise holds `entries`, the table's rows without header and separator lines, and `openCleanup`, the rows whose last cell is neither `none` nor starts with `done`; both are null when the file was not read.
The text output prints `writes writes.md: <n> entries, <n> open cleanups`, or `not read`.
In a table whose header row has an `Authority` cell, each row whose Authority cell is empty, only backticks or missing (a short row) adds the warning `write '<first cell>' has no Authority (<file>:<line>)`; a table without that cell is not checked, and the warning doesn't change the exit code.

It warns on each item under `## Log` in `decisions.md` that is marked `answered by: agent` and names a sign-off (`sign-off answered by an agent`) or an acceptance (`acceptance answered by an agent`), with its file and line.
The agent writes the marker itself, so the warning catches honest marking only.
Neither changes the exit code.

### Exit codes

Exit codes: `0` clean, `1` violations, a missing plan in a targeted plan folder or a refused sign-off, `2` usage error or malformed header, `3` internal error.

### Agents

Agents: run `plan facts` only when the environment `pac` is signed in to is one the user named in the session.

## mcp

### Synopsis

`mcp` runs a Model Context Protocol server over stdio until the client closes stdin (exit `0`, or `3` on an internal error).

### What it does

A tool input is refused, with an `error:` line and nothing run, when a string holds a control character or an unpaired surrogate or is longer than 4,096 characters (counted in code points), or when `paths` has more than 50 entries or `envs` more than 10.
Each tool's input schema in `tools/list` states these caps as `maxLength` and `maxItems`.

When a CLI command exits 1 with a report, the ordinary tool response can have `isError` false. Always read the report. A malformed plan header returns an error and can still include JSON. An empty result, an unreadable response or a missing report supplies no evidence.

For `plan_status`, require the expected plan path and body hash. Read `violations`, `warnings`, `signOff` and the individual reports. Removing a required review can leave `signOff` at `valid` and add a violation. A stale report can produce only a warning. Check the current review itself for independence and unresolved findings before any protected decision. See [reading a status report](USE-WITH-AGENTS.md#reading-a-status-report).

An input line that is not JSON gets a JSON-RPC error with code `-32700` and `id` `null`, and the server reads the next line.
Besides the tools of the commands above, `dlp` and `manifest` return the JSON of `dlp --format json` (without `--out`) and `manifest --format json`; both read only files.
The tool `deploy_apply` always passes `--require-reviews`, for its dry run, the dry run before its form and the import, so a report that turns `blocked` while the form is open stops the import; it has no way to turn the check off.
Its tools, what they write, and how Claude Code and Codex start it: [Use from an agent (MCP)](USE-WITH-AGENTS.md#mcp-server).
