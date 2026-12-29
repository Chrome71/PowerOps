# P03 · Validate the flow before a mock or a skipped branch can hide malformed actions

Tier M. Local simulator and fixtures only. No external calls, retry or concurrency claims, new schema, benchmark edits or changes to the recorded cloud run.

## Evidence and scope

The package returned Finished for a mock with a missing action type and for eight malformed paths hidden in an untaken branch. The public ALM cancellation fixture lacked checks for the written status and the no-environment branch. The M14 block order and M58 documented capture remain the references. The ecosystem register was checked. No existing Microsoft integration or external service assumption changes here.

## Changes

1. Check action identity, type and the shape of required action blocks before mocks and trigger selection. Keep an unknown but well-formed action type path-dependent.
2. Resolve each block's dependency order once, including inactive branches. Reject malformed dependencies, cross-block names and cycles before executing. Preserve the first-ready rule, termination, runtime status and timeout handling and the simulator budget.
3. Add offline cancellation checks for the update target, cancellation value and missing build environment. Keep connector results explicitly mocked.
4. Explain the boundary of structural checks. Keep skipped-action error codes following termination open where no independently reviewed capture establishes their value.

## Acceptance

- Reproduce the nine false passes. Refuse them without calls. Include a skipped trigger, empty loop and early termination, forward references and ordinary mocks.
- Match all supported M58 assertions. Each of the other 29 cases must still stop as unsupported. Compare every selected field of the other records against the separately frozen key and disclose any mismatches.
- Exercise the four capture and five cancellation mutations, missing mocks, swapped inputs, timeout, skipped body and conversion. Separate simulator-only evidence from documented executions.
- Run full Linux tests with all three temporary roots, formatting, pack and replay against the installed package. Independent review and three new designs with two reviewed recordings each are still required.
