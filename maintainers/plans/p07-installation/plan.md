# P07 · Separate a working installation from a verified client

Tier M on the maintained line. Local checks, tests and guidance only. No plugin update, version edit, client launch, kept-role change, live check or external permission.

## Observations and boundaries

The Linux single file ran 42 rules and both sample cases in an empty profile. With neither optional tool present doctor returned 1. The installation prompt required all three commands to exit 0. With inert binaries present, doctor reported the PowerOps plugin as ok even for mismatched, mixed and blank version records. It cannot establish which plugin is active.

The compatibility register and changes ECO-0011, ECO-0015, ECO-0032, ECO-0043, ECO-0045 and ECO-0047 were checked. Use the existing version 2 installation record only. Do not follow install paths or infer enablement, credentials, licensing or a client's interactive features. The CLI build metadata suffix identifies a clone. Compare the recorded plugin version with the CLI's release version.

## Implementation

1. Keep command and JSON shape stable. Report different or mixed PowerOps plugin versions as failed. Treat blank, unusable or unreadable records as unchecked. A match must name its limits. Keep Microsoft plugin checks and missing optional tool behavior intact.
2. Correct the quick start, exit guidance and local CI and client verification steps. Explain which evidence is private, unverified, stale or interrupted. Provide a safe way to compare the seven installed skills privately. Preserve names and instructions of all evaluated roles.
3. Compare installed, embedded and generated copies on clean profiles. Check links, extra files, stale content, conflicting reruns, explicit force, unchanged reruns and project-local decoys without starting them.

## Acceptance

- Verify installed version, command flags and examples, 42 rules, two intentional warnings, three unchecked Canvas rules and two passing flow tests. Withhold optional tools and demonstrate both absent and inert cases without calls.
- Report the stale and mixed records, never credit a blank or control-bearing version. Check the release and commit-suffixed variants. Compare plugin bytes separately.
- Rehearse negotiation, missing or cancelled forms and recovery with fakes. Check both plugin inventories, full Linux suite, format, local release scripts and installed package behavior. Keep real clients, hosted CI, independent operators, native Windows and independent review separate.
