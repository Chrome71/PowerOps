# Finish Details: Export, Design Check and Review Linking

## Export, `.gitignore` and flow tests (section 4, step 2)

- If `pac` isn't available, export with the Web API's `ExportSolution`, keep the zip (which `powerops analyze` and `powerops test` both read), and tell the user it isn't unpacked.
- In `.gitignore`, include `*.msapp` and a line for each of the unmanaged zip, the managed zip, its settings file and the managed unpack folder, because a canvas app's `.msapp` caches the URL of the environment it was made in and the zips and managed unpack folder hold those `.msapp` files.
- If `git ls-files` shows an `.msapp` or a settings file already tracked, tell the person and name `git rm --cached <file>`, which stops tracking it and keeps it on disk; running it stays theirs.
- Flow tests are `*.flowtest.json` files in the folder that the repo's PowerOps Action `tests` input names, else `flowtests/` at the repo root: one test for each path through the flow that the plan describes, with a mock for each connector action (see https://github.com/Chrome71/PowerOps/blob/main/docs/FLOW-TESTS.md). Never paste a real run's raw outputs without replacing tenant URLs, ids, emails and names.
- If a test reports `unsupported`, tell the user and let them decide. If the solution is not in the repo yet, say "not verified" and why.

## Design check format and loop (section 4, step 4)

- Get a screenshot of each built screen at the plan's form factor, and of each state reachable without writing data: with a browser tool if available and the person is signed in, otherwise from the person.
- Compare each screenshot with `mockups/prototype.html`, read `mockups/prototype.map.md` for the built control or component, and compare against sections 2 to 4 of `look.md` in `powerops-plan/references/`.
- Write `docs/plans/<name>/design-check.md`: `# Design check: <name>`, then for each screen its scores (using the scale in `baseline.md` beside `look.md`) and one line per gap: `- <screen>: <what differs or fails>; <the control or theme setting that closes it>; fixed|open`.
- Fix each gap the plan's `Steps` allow by changing that control in place, and re-inspect at most three rounds. A gap requiring a plan change stops under rule 6 of section 3. A save or publish for an in-plan fix is covered by the sign-off (rule 7 of section 3).
- With no screenshot of a screen, write "not checked" and why; never grade an unseen screen.

## Verification, security review and `deploy-hash` linking (section 4, step 4)

- **Fresh context:** Take the first route your agent supports. Claude Code invokes the skill directly (`context: fork`). An agent that can start a subagent with clean history starts one. Otherwise hand the request to the user for a new session and wait.
- **Inputs in the request:** Name the plan, current solution, previous solution, settings file, test folder and any live evidence from step 3. The settings file is the one deployment imports (`<zip name>.settings.json` beside the zip in the deploy folder), and both reports record its hash.
- **Unpacking a managed deploy zip for review:** When the deploy folder holds the managed zip to deploy, unpack it into a gitignored folder inside the repo outside both the deploy folder and source folder (such as `review/ContosoApp_managed`) using `dv-solution` or the person (`powerops-implement` never runs `pac` itself apart from its sign-in probe):
  `pac solution unpack --zipfile <zip> --folder <folder> --packagetype Managed`
  Name that unpacked folder as the current solution and also name the zip.
- **How deploy routes check links:** `deploy_apply`, `deploy gate` and the GitHub Action import a zip only when both reports in the plan folder are `ready`, match the current plan, carry the zip's SHA-256 in `deploy-hash:`, carry the digest of a fresh `pac solution unpack` of that zip in `solution-hash:`, and carry the settings file's SHA-256 in `settings-hash:`. Commit both reports; any rebuild of the zip or edit to settings requires re-running both roles on the new unpack.
- **Fallback if unpack digests differ:** Only when `deploy-hash`/`solution-hash` verification fails (e.g. a different `pac` version or unpack option), re-run both roles pointing directly at the zip in the deploy folder as current solution (those reports will mark roles, tables, forms and views "not verified" since roles cannot inspect zip internals), or leave the import to the person whose CLI `deploy apply` warns and continues. Re-run `powerops-review-security` after any subsequent solution change before `powerops deploy plan`.
