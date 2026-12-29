---
status: signed-off
review: skipped
environment: null
depth: deep
supersedes: null
signed-off: 2026-12-21
signed-off-hash: f3375a18a9116233e4d36da7156ebbab21a78b8cfdc631786f2da72dfacfd68f
---

# A03 · Identify table deletion risks in a managed upgrade

## Goal

A release operator comparing installed tables demo_A and demo_B with a managed upgrade containing demo_A and demo_C must see demo_B as a deletion risk. If the target or ZIP cannot be identified completely, the preview must say why it is incomplete and prevent an approval based on it. A count is never proof of identity.

### Out of scope

No automatic import, change in consent, weakening of reviews, new credentials, live exercise, tenant export, canvas identity inference, or new support for undocumented component types. Exclude unrelated changes on other development lines. A separate policy decision covers mandatory review coverage.

## Users

A maker inspects an upgrade before requesting review. A reviewer inspects the exact input identities. The release operator reruns the checks against the intended target and sees any refusal before a write.

## Data

1. Read the existing compatibility and open-change registers first. Microsoft Learn checked on 2026-12-21 describes component type 1 as Entity and ObjectId as the associated object identifier in the [solution component reference](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/entities/solutioncomponent). The [metadata query guide](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/webapi/query-metadata-web-api) describes EntityDefinitions and MetadataId. These references alone do not establish that every type-1 membership represents a full table root or that every segmented case is safe to join. <!-- plan-status: allow -->
2. For each target solution preserve type-1 membership, object ID, root identity and segmentation information separately from the saved drift snapshot. Use a deploy-only map scoped to environment ID and solution, keyed by component object ID. Never put a table name in the snapshot's agent fields. Treat an absent map as unknown whenever a table must be matched. Never infer from display names, row order or count.
3. Exercise a projected metadata response containing MetadataId, LogicalName and SchemaName through a fake of the existing read boundary. Require an exact, unique ID match for every relevant root, one unambiguous canonical name per table and consistency with the ZIP naming convention. Reject blank, duplicate, conflicting, cross-solution and stale coverage. Reject ambiguous roots and unresolved subcomponents. Extra unrelated metadata must not become memberships. Use ordinal case-insensitive comparison and deterministic ordering. A denial, excessive response, malformed body, missing page or continuation that cannot be safely resolved leaves the result incomplete.
4. Before enabling a production mapping, obtain separately authorized, independently labelled evidence for full and segmented roots using the actual supported version. Demonstrate the ID join and the name convention. Record counts and scrubbed provenance in compatibility evidence. If this is unavailable, keep the production mapping unqualified and refuse an uncertain managed upgrade. Exercise the comparison with synthetic complete and incomplete data offline. This plan grants no tenant access.
5. Keep the existing snapshot digest exactly as documented. Add an explicit versioned deploy-plan input for the table identity evidence and coverage, separate from the snapshot digest. Bind environment, solution, membership, canonical names and completeness with an unambiguous, deterministic encoding. Reordering cannot change the digest. A changed identity, coverage or membership must invalidate the preview even if the set difference is unchanged. Bump the deploy-plan schema and hash domain together, update the closed schema, reader, writers, goldens, reference and consumers, and refuse stale plans with instructions to regenerate. Do not change the saved drift schema.

## Automation

Only the existing target reader may acquire evidence. Reuse its non-shell argument, approved-host, timeout, response-size and secret-handling boundaries. Do not follow arbitrary continuation URLs or add a second authentication path. Use bounded reads. Do not attempt metadata resolution for a first install, skip or unmanaged update. A validated managed upgrade reports the sorted set of installed names missing from the ZIP, once each, with deletion risk and potential data loss. Unknown identity is a blocking finding even if the existing count lower bound is zero. Retain any useful lower bound with explicit uncertainty. Keep canvas count limitations separate and visible.

For a managed upgrade requiring layer evidence, a skipped or incomplete layer read also blocks. Keep the existing limit of 50 mapped candidates. Guarded dry runs must recompute both coverage and the reviewed inputs before any import, even if a saved report claims to be clear. Reject an older schema, malformed receipt, missing evidence or a changed input. Preserve existing conflicts, dependency checks, review requirements and explicit target consent.

## Screens

None. Update text and structured reports and the command reference. Distinguish known deletion risk, verified same set and incomplete identity or layers. No new screen or prototype is required.

## Environments and route

Local synthetic fixtures and fake process and HTTP callbacks only. Bind the plan to one environment ID. No real reads or writes, model calls, pushes, pull requests, releases or deployment approvals.

## Solution and publisher

Use synthetic App with publisher Demo and prefix demo. Managed versions 1.0.0.0 and 2.0.0.0 cover the upgrade. Keep existing installation, skip and unmanaged neighbors.

## Tier and governance

Tier L from the governed 27fe499 line. Protected scope is the relevant files in src/PowerOps.Core/Deploy/ and the deploy-plan schema and index in docs/schemas/. Supporting edits include the CLI target reader, query and parser helpers, reports, tests, examples and command documentation. No kept role, release-managed field, Action policy or unrelated schema change. Require owner sign-off on this body before protected implementation, a fresh review of the changes, passing CI and the owner's tier-L label at any later pull request.

## Depends on

Release pin verified locally. Keep temporary-path repairs test-only. Hold use of the live join until separately authorized evidence is recorded. Reopen this plan for a changed assumption or broader protected scope.

## Constraints

Do not log tokens, URLs, metadata payloads, raw identity maps or untrusted diagnostic values. Never treat a missing read as an empty target. No extra dependencies. The solution's existing managed/unmanaged conflict always wins.

## Assumptions

A type-1 ID and a name are different evidence. Both are required when matching. Even a correct membership comparison predicts a risk and cannot certify actual data removal or the effect of another solution layer.

## Open questions

None for offline implementation. The live mapping remains a separate qualification gate.

## Questions for your admin

None for the offline tests.

## Steps

1. Record the failing A+B to A+C case and passing unchanged neighbor. Add a table-driven regression against independent expected names. Include A+B to A, A+B to A+B+C, changed IDs with stable names, case changes, reordering, empty sets, duplicate roots, bad IDs, blank names, denied reads, unexpected pages, stale or swapped maps, partial and segmented roots, canvas-only, installs, skips and unmanaged updates.
2. Implement the isolated map, membership validation and conservative fallback. Add fake-reader tests for correct projection, no unnecessary read, same-environment binding, bounded failure and redacted errors. Test 49, 50 and 51 eligible layer records. Require complete evidence for the first two with successful reads, and explicit refusal with no over-budget reads for the third.
3. Implement set comparison, blocking incomplete coverage, versioned inputs and deterministic hashes. Verify DeployPlanTests, DeployPlanFileTests, DeployApplyTests, DriftLiveReaderTests and OutputSchemaTests. Replay through preview, saved-plan reader and guarded dry run. Edit each bound input and the claimed blocked flag separately. Require refusal before any fake import and exact output for a clean dry run. Check the old schema refusal.
4. Run the locked build, full tests, formatting and pack on the governed candidate. Verify all updated schema examples and command outputs, a valid signed body, the protected diff and independent review. Save redacted before and after evidence. Keep qualification open pending captured mapping evidence. For rollback, revert this slice as a unit and invalidate its saved plans. Do not reuse those plans on older binaries.

## Risks

Unsupported segmentation or unavailable metadata can stop a valid release. Explain the missing evidence and require a fresh preview after correction. Guessing a name could hide a destructive change. The conservative refusal remains in place until the mapping is proven. Schema migration requires coordinated consumer tests before promotion.

## What the owner signs

This exact body authorizes local offline implementation and tests of the described Tier L scope, including the deploy-plan schema migration and blocking uncertain managed upgrades. Independent review and any operational authorization remain separate.
