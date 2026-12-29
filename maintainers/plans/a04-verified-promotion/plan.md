---
status: signed-off
review: skipped
environment: null
depth: deep
supersedes: null
signed-off: 2026-12-21
signed-off-hash: c8ec04c319f6810893469ac0a79b203fe90339fc6d173a8de6dff957e47acdc9
---

# A04 · Require evidence for guarded promotion

## Goal

A pair of ready reports can describe work with every check unverified. Decision 70 permits that for coverage. Keep the historical coverage result for reporting, and require a separate release decision for every guarded import. Refuse before dispatch when proof is missing, ambiguous or stale. This is a deliberate tightening of the existing guarded routes.

### Out of scope

No live call, model use, kept role edit, verification waiver, release, version-file edit, unguarded automation, migration of old approvals or change to the person's per-environment consent. Do not change the meaning of a neutral hook event or turn a self-reported model name into proof of who wrote a report.

## Users

Makers specify required checks up front. Reviewers return their existing reports. A person reviews the exact preview, confirms the target and controls promotion. The Action, MCP client and hook must not accept weaker evidence than a local guarded dry run.

## Data

1. Use one signed plan folder per imported ZIP, with no pooling of reports or checks across folders. Keep the existing plan body hash and sign-off validation. Require `review: done` and a readable, current, fresh-context `review.md` with no open High. The release policy applies to the **solution's** signed plan. This implementation plan is not a solution approval.
2. Require exactly one `## Release checks` section in the signed solution plan. Use plain ordered rows `- <name>: required` for `analyze`, `test`, `diff`, `manifest`, `settings validate`, `comparison with the plan` and `live checks`. A check can be `not applicable (<reason>)` only for test with no cloud flows, diff on a first install, or settings validation with no file. Live checks can be explicitly `operator (<reason>)` when assigned to the human outside this offline gate. Never count those as passed. A signed requirement cannot be weakened in a report. Analyze, manifest and comparison with the plan are unconditional. The security coverage list in the existing security role is mandatory. The user guide will show the exact format.
3. Reuse the reports' prescribed headers, `## Checks`, `## Coverage` and findings sections. Require both reports to be ready, current and fresh, each tied to the same reviewed ZIP or the proven unpack and the exact settings digest or explicit `none`. Check any stated input against the content that was reviewed. An absent settings line is insufficient for the strict path. Require unique headers, sections and rows. Reject malformed, missing, duplicated, contradictory or unverified required results, hidden duplicates and unresolved High findings, including a malformed High section. Ignore fenced examples as evidence. Require `done` for required verification rows. Require concrete evidence, a referenced resolved finding, or an explained inapplicability for each security coverage row. Reject unknown or unverified security coverage. Preserve existing open-Medium reporting. No edit to the evaluated roles or their copies.
4. Run the existing analysis engine on the exact ZIP before guarded promotion, with no baseline, default error threshold and no output file. Refuse a failed, incomplete or omitted analysis. Reuse validated settings and solution inputs. Do not execute report-provided command text. The gate can verify recorded outcomes, the analyzed bytes and the review linkage. It cannot prove the human or model identity, or independently repeat a live check from an export.
5. Bind the exact plan body and review, verify and security report bytes to the saved deployment preview with a deterministic per-ZIP review digest. Include the selected plan identity, explicit absence of settings, target-bound deployment inputs and the check policy version. Use a new hash domain and deploy-plan schema for this additional approval input. Keep drift and plan-status formats unchanged. A preview without eligible review evidence remains useful for diagnosis and cannot be applied as a guarded release. Regenerate it after reviews. Reject older plan files, stale digests, changed dependencies and altered recorded inputs. Recompute actions from the ZIP and target, never from a saved skip or a user-provided action.

## Automation

- Reuse the common deploy planner, review check and dry run. Preserve the existing report-only checker and its historical all-unverified compatibility test. A plain manual CLI command without `--require-reviews` retains the human-only path and must not claim guarded approval. An agent cannot use it to deploy.
- Tighten `deploy apply --require-reviews`, `deploy gate`, MCP `deploy_apply` and the Action's plan-file route. Keep one shared strict decision. A guarded dry run performs no import. A missing review must refuse before any import or deployment prompt. A successful prompt never repairs failed verification. A target, saved plan, review, settings, ZIP or action change before dispatch invalidates the approval. Confirm again after rebuilding a changed preview.
- Refuse an Action plan-file request with `require-reviews: false` before any dispatch. Do not change the release pin. Retain event, repository, environment and identity checks. Keep unrelated hooks neutral. Keep no-form, decline, mismatched target, timeout and re-prompt behavior fail-closed. A successful operator-controlled test deployment may call only its fake import, once per planned import, in order.
- Use existing bounded file readers and path controls. Do not follow links, accept malformed JSON or include untrusted report text, credentials or full paths in refusal messages. Emit the first actionable failed requirement and the affected ZIP. Do not imply a deployment took place on denial.

## Screens

None. Use the existing command, hook, MCP and Action surfaces.

## Environments and route

Local fake targets, processes and HTTP responses only. Use no production configuration or real credentials. Run no real deployment, live read, push, pull request or publication. A02 native Windows and A03 independent review and mapping qualification remain necessary for release even if local implementation proceeds in parallel.

## Solution and publisher

Use synthetic solutions and the existing seed in the local deployment tests. Cover an install, managed upgrade, skip, unmanaged update and a multi-ZIP dependency chain. No new tenant solution.

## Tier and governance

Tier L on the governed release line, after the local A03 tests. Protected scope covers relevant deployment code in src/PowerOps.Core/Deploy/ and the deploy-plan schema and index in docs/schemas/. Supporting changes include the plan report reader, CLI and MCP handlers, Action scripts and action.yml inputs, tests, command documentation and examples. Preserve release-managed metadata and kept roles. Require owner sign-off for this policy and body, fresh code review, CI and an owner-applied tier-L label on any later pull request.

## Depends on

A02 and A03 remain upstream release gates. Use an isolated local candidate with their passing Linux checks and explicit unresolved qualifications. A04 changes neither the published release nor existing managed installations.

## Constraints

Never equate an advisory coverage result or the presence of a review file with release authorization. Never grant a credit for a missing check. The evidence contract must be implementable with the existing role output. A required change to the kept roles stops this slice for the governed evaluation process.

## Assumptions

Current behavior is established by Decision 70, the later settings check, and the all-unverified CLI and gate fixtures. No new external protocol is introduced. Use the recorded compatibility and open-change registers for existing integrations. Changes to third-party behavior, if discovered, need separate compatibility investigation.

## Open questions

None for the proposed local implementation.

## Questions for your admin

None for the offline fixtures.

## Steps

1. Preserve a failing strict counterpart to the all-unverified example and the positive historical coverage result. Exercise the new matrix and report parser with one missing or malformed field per fixture. Test repeated headings, case variants, fenced examples, wrong inputs, other plans, stale roles, mismatched settings, absent signatures, open findings and unverified checks.
2. Introduce the shared decision, preview digest, migration, schema fixtures and independent replay of analysis. Check changed report bytes, ZIP, settings, policy, dependency and target after preview. Rebuild and refuse a fabricated skip. Require a valid direct ZIP and unpack case with no import during a dry run.
3. Exercise the same valid and invalid cases through CLI, MCP, the hook and Action stand-ins. Record all simulated prompts and calls. Test missing form support, decline, wrong target, stale approval, a different run, an unrelated hook, a disabled Action review and a valid synthetic approval. Refusals have zero imports. One eligible fake import happens once per ZIP in plan order.
4. Verify the warning-free locked build, tests, format, local package, release pin, signed plan status and protected-file list. Document the breaking policy, proof limits and recovery. Retain all failing and passing examples and require independent review before release. To back out, revert this slice together, invalidate affected previews and require a fresh review. Never automatically retry a deployment.

## Risks

Old reports and previews can no longer authorize a guarded release. Provide a migration example. Constrain prose parsing to declared sections and unambiguous outcomes. Keep diagnostic coverage distinct in output. Do not add a switch that silently restores the previous guarded policy.

## What the owner signs

The owner authorizes local offline implementation of the stronger guarded release policy, superseding Decision 70 only for guarded promotion. This includes binding reviews to a regenerated deployment preview, rejecting Action review opt-outs and retaining the explicitly human-only, unguarded CLI path. It grants no live, merge or release authority.
