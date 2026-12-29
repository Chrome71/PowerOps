# P06 · Refuse incomplete test discovery

Tier M. Offline reader and CLI only. No schema, platform service, skill or dependency changes.

With two passing cases, a linked tests root, linked solution root, linked test file, linked test directory and unreadable subfolder all produced exit 0. The first two were followed and the other three silently reduced the set. A result over part of a suite cannot qualify as a complete run.

1. Keep the existing library discovery method available. Request complete discovery for the CLI and its MCP caller. Reject linked roots, matching test file links, test directory links and unreadable test directories before execution. Preserve documented build-directory exclusions, case handling, sort order and folder limits.
2. Refuse a partial solution search if the CLI learned that a directory was inaccessible. Preserve notes from the selected solution reader for unexamined components. A public test summary must not hide an input gap behind a passing count.
3. Check all five failures, including an untrusted file outside the root. Prove no report replaces a prior file. Keep a positive pair and an excluded-directory control, plus original discovery tests, cross-channel replay and the full regression suite.
