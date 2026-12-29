# P04b · Require an actual comparison before reporting conformance

Tier M on the isolated 7a1fdf1 branch only. No merge, release, schema change, skill update or new dependency.

The documented sequence of plan init, plan log and conform on the sample returned exit 0 and conforms with only schemaVersion. An existing CLI test explicitly expects 0 after default initialization. This distinguishes a syntactically valid contract but cannot establish agreement with an export. The readiness acceptance criteria require missing evidence to remain incomplete.

Keep initialization, logging, signature format and v1 syntax unchanged. Do not turn a signature or settings file into a solution check. Return the existing incomplete result, notChecked reason and exit 1 when a parsed contract imposes no comparison. Preserve stronger error dispositions, precedence of tampering, explicit input reads, and an actual negative restriction such as forbidding extra flows or roles.

Test schema-only, empty object, empty arrays, unconstrained flags, optional variables with no constraint and a signed placeholder. Check a matching solution, wrong identity and each list family with a real comparison. Cover CLI and MCP and replay the Usage examples. Repeat the 66 role and 41 lifecycle cases, full Linux suite and format. Keep the current Harness pin unchanged. Independent review and any protected integration remain separate.
