---
status: draft
review: pending
environment: null
depth: quick
supersedes: null
---

# P01 · Account for missing Canvas source

## Goal

An app with declared source and no readable source must leave a named gap in the comparison. The same omission must be visible when analyzing formulas.

## Scope

The offline XML, ZIP and YAML readers, Canvas formula coverage, comparison notes, command guide and tests. Tier M. No schema, benchmark, deployment, release or external service changes.

## Changes

1. Track missing source by metadata name independently of the display name. Editor state alone cannot stand in for a screen. Preserve validation and read budgets.
2. Check app names on both sides, including additions and removals. Retain the metadata change, direction, existing coverage entry shape, digest rules and exit codes. Keep incidental bare metadata without declared source quiet.
3. Report skipped formula checks when the declared YAML source is missing or limited to editor state. Preserve the XML package diagnostics and avoid printing formula contents.

## Verification

- First reproduce missing coverage on the unchanged candidate. Test added, removed, matched, editor-only, pointer, empty and complete packages and unexpanded YAML. Check sides, notes, changes, analysis and read caps.
- Replay the frozen 23 self-comparisons and 57 probes on the released package and repaired build, including equivalent encodings, opaque changes and refusals.
- Verify format, build, the full offline suite and packaging. Review the change before merging. An incomplete result cannot qualify a release, even on exit zero.
