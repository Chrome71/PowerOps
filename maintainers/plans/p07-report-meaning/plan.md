# P07a · Distinguish a returned report from approval

Bounded Tier M, internal CLI guidance, tests and agent documentation. No change to the exit mapping, server discovery, public schema, kept skills, signing rules or release gate.

The installed P5 and 3f30388e84b8 probes agree. CLI exit 1 with a JSON report is a tool response with isError false. Removing the review leaves a matching body hash and a violation. A stale report can produce a warning with exit 0. A current hash also says nothing about a missing fresh-context statement or an unresolved High. Propagating a valid signature alone would hide those cases.

1. Test the real CLI and stdio server on an approved synthetic body, removal of the referenced review and a subsequent body change. Require the same JSON. Keep existing failure behavior for a malformed header.
2. Point the plan_status tool description and agent docs at signOff, violations and the actual review. In Harness, verify the same behavior with the pinned package, preserve the role limits and existing inventory and exercise the evidence reader against both exit codes.
3. Test the shipped tool description, recheck locally generated assets and the complete Linux suites. Record Windows, real clients, independent users, owner decisions and independent review separately. Every check runs offline. Reject any promotion based on this walkthrough.
