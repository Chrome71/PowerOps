---
status: draft
review: pending
environment: null
depth: quick
supersedes: null
---

# P02 · Missing workflow and Canvas metadata

## Goal

A solution that declares a workflow or app but lacks its metadata must disclose the gap across offline checks. A missing flow body or category must also prevent a complete analysis. This reopens the omission checks in P01.

## Scope

Tier M. Use the existing manifest types 29 and 300 and the current flow category rules. Keep the v9 comparison, v1 analysis, v3 inventory and v1 policy formats. No new licence or policy interpretation, external calls, role text, protected paths or release changes.

## Changes

1. Share identity checks between analysis, comparison and inventory. Preserve the pre-existing refusal for a named JSON file that is missing. Retain metadata-only classic workflows and business rules.
2. Name affected rules and omitted parts. Withhold unused-reference and unused-table claims that require complete usage information. Do not hide independent findings.
3. Identify incomplete sides in comparisons. A missing file for a still-declared component cannot establish a component removal. Keep real removals and known metadata changes visible.
4. Carry app metadata omissions through inventory into policy checks. The existing guard must refuse a reviewed ZIP when it cannot run required analysis.

## Verification

- Reproduce on the P01 package with a manifest-only workflow, absent category or definition, missing app metadata and missing JSON. Test both sides and real removals, including the deliberately trimmed ALM Makers fixture. Confirm the guarded fake import count stays zero.
- Run the 42 pairs, the policy, schema, reader, output and baseline tests, three full Linux suites, package and repeat the comparison probes. Check JSON, SARIF and Markdown wherever available. Recheck downstream rejection by the unchanged Harness.
- Require review before merging. Scope and date claims for policy snapshots stay limited to the evidence actually supplied.
