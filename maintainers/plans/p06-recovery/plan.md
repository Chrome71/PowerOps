# P06 · Tie recovery to the right environment and preserve evidence after a stop

Tier M. Bounded CLI decisions, reports and offline tests on the maintained P03 build. The protected deployment library, schemas, workflow files, skill text and existing approvals remain unchanged.

## Evidence and scope

The CLI checks plan hashes before dispatch. The solution read after dispatch uses the caller's target again. It must prove that the resulting environment ID matches the one used by the import and that the reported solutions are unambiguous. A launcher exception can lose the partial record. Pattern-based masking of free-form tool diagnostics cannot remove an arbitrary secret.

Checked the ecosystem compatibility rows for the .NET SDK, pac, MCP, client builds, GitHub Action pins and environments. ECO-0012, ECO-0015, ECO-0024, ECO-0043 and ECO-0045 describe differences under monitoring. This work changes internal checks and output handling only. There is no new external call, changed argument, protocol, dependency or service claim.

## Changes

1. Validate explicit target IDs and the returned solution set. Bind a successful post-import read to the ID used for dispatch. If read-back evidence is missing, ambiguous or from another target, keep completed rows and return 3 with no inferred after state.
2. If the import runner loses its result, preserve earlier success, mark the affected row unknown and leave later work unattempted. Do not claim that a dispatched failure left the environment unchanged. Never retry.
3. Keep structured error reasons and exit codes. Omit arbitrary tool response text from console output, including stderr. Keep the public recovery guidance and the read-only CI example aligned.
4. Use synthetic inputs and the existing injected test doubles only. Do not invoke a real client or take a write path from a shell, MCP connection or Action.

## Acceptance

- Prove wrong-ID, missing or duplicate row, independent stale inputs, timeout or exception after dispatch, failed second import, denied reads and withheld text. Distinguish negative evidence from absent evidence and retain completed rows.
- Check package, clean build, local Action scripts and supported read-only MCP calls against common cases. Repeat clean Linux runs three times after a move, including paths with spaces. Scan outputs for planted values and exercise link and output protections.
- Run the full suite, locked build, formatting and package replay. Preserve Windows, hosted CI, authorized clients, live evidence and independent review as separate gates.
