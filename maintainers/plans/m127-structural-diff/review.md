plan-hash: 4ad8b920c352188cca9e0b21f653e058a0867f43a6c545ff200c08899cb1328e
model: claude-fable-5-2
fresh-context: yes
state: ready

Environment facts were not read: the plan's `environment:` is null and no `pac` session was confirmed, so `powerops plan facts` and `pac` were not run. The review is from the repo only.

Tools (item 12): `powerops`, `dotnet` and `git` are on PATH; the `powerops-review-plan` skill is in the repo. The session's own plan review and work review (Steps 2 and 10) can't be checked from here; no finding.

Not applicable (items 1 to 8): the plan builds no Power Platform artefact (`Solution and publisher: None`, no tenant call), so publisher, connection references, licences, DLP, route between environments, managed state, data volume and security roles give no finding.

Checked against the repo at the worktree's commit, by reading only (nothing was built and no test was run): the cited lines of `SolutionDiff.cs`, `DeployReviews.cs`, `DiffCommand.cs`, `DeployCommand.cs`, `LoadContext.cs`, `YamlReader.cs`, `DiffReport.cs` and `DocsDriftTests.cs` hold what the plan says; the three callers that feed `SolutionDiff.Compare` are the ones Step 6 wires; `CanvasFormulas` is already read eagerly, so the `.pa.yaml` digests add no read; every file of `powerops-seed/v1`, `powerops-seed-yaml/v1` and `agents/dataverse-tools` is in Data row 4's compared or ignored sets; the eval cases hold the role, app-module, field-security and `.msapp` files that D9 accounts for. The plan and `decisions.md` hold no URL, GUID, email or person's name. Open questions: 0. Admin questions: 0.

## Findings

### High

No findings.

### Medium

No findings.

### Low

#### R1. Two build details are settled only in the log's watch notes
- Area: 13. Buildability
- Finding: The last log entry of `decisions.md` settles two things the plan body leaves open. (a) Data row 3 says a table's `SettingsDigest` excludes `RibbonDiffXml` and that `SettingsDigest` decides `definition changed`, while Data row 1 says the ribbon file is compared; the log gives the changed-table digest as settings plus ribbon and adds a ribbon-only test, but no line says a ribbon-only change is reported as `changed table: definition changed`. (b) Data row 2 calls `Role.PrivilegeLevels` "name to level"; built as a map, it can't carry the duplicate privilege that Data row 1 and Step 6's `duplicate-key` test need, and only the log says it is an ordered list of pairs.
- Suggested fix: Answer in `decisions.md` that a ribbon-only change gives `changed table` with `definition changed`, and give the executor of Steps 5 and 6 the five watch notes word for word. If the body is edited instead, Step 2's rerun applies.
- Resolution: accepted — ribbon-only change emits changed table with definition changed and distinct digests; all 5 Round-11 watch notes passed to Steps 5 and 6

#### R2. Done 6 rests on two inputs that P5 does not record
- Area: 9. Testability
- Finding: Done 6 says the `dataverse-tools` fixture and the agent pairs that `DiffCommandTests` builds from the seed keep `notCompared: []` or their exact notes. P5 records the inspection of the `new-ui` zips, the column-security zips and the seeds, not of these two. This review read them: the fixture's files are all in the compared or ignored sets and its customizations file holds no uncompared non-empty element, and the built pairs add only `bots/` and `botcomponents/` files of an agent the reader knows. The claim holds, but the record is missing.
- Suggested fix: Add one P5 line in `decisions.md` for `agents/dataverse-tools` and the test-built agent pairs, or accept this finding as the record.
- Resolution: accepted — agents/dataverse-tools and test-built agent pairs verified and recorded in decisions.md

#### R3. Done 9 does not say which build runs `plan status`
- Area: 9. Testability
- Finding: Done 9 and Step 10 run `powerops plan status` on this plan and ask for no violation. The `powerops` on PATH is an installed build from before Step 4, so it prints no `signOff`; the plan asserts `signOff: valid` on a real signed plan only in the check outside the repository (Step 10, D5).
- Suggested fix: In Step 10, run `plan status --json` on this plan from the branch build as well and record `signOff: valid` in `decisions.md`.
- Resolution: accepted — Step 10 runs branch-built plan status --json and records signOff: valid

#### R4. The other skills that read `plan status` are not named
- Area: 10. Unanswered areas
- Finding: D1 and Risks say the two kept roles keep reading `status` rather than `signOff`. `powerops-plan`, `powerops-implement` and `powerops-prototype` also run `plan status`; the plan does not say whether they stay as they are. They are not protected paths, and a changed body is still a violation they see, so nothing breaks.
- Suggested fix: Add one line to `decisions.md`: these skills are unchanged in M127 and keep relying on the violation, or name the milestone that moves them to `signOff`.
- Resolution: accepted — powerops-plan, powerops-implement and powerops-prototype stay unchanged in M127
