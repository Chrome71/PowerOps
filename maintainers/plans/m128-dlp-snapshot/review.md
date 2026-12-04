plan-hash: aabb83289785c831143d017e3c2f0ec3fce6f6f6713c655aa41668e2f004fc99
model: claude-fable-5-2
fresh-context: yes

Environment facts were not read: `powerops plan facts` was not run, and the plan's `environment:` is `null`. The review is from the repo, `plan.md` and `decisions.md`.

Tools (item 12): `dotnet` is callable (the worktree CLI ran `plan status` and `inventory`). `git` could not be checked with `command -v`: the call was not permitted in this session. No finding.

Checked against the repo at the plan's base commit: the cited helpers exist with the stated behaviour (`InventoryReport.Redact` is internal and `Segment` private, `ExpressionFunctions.ParseJson` rejects duplicate keys, `RuleHelpers.CloudFlows` throws on invalid client data instead of skipping the flow, `TextReport.WriteNotes` caps at 20, `Redaction.Writer`, `LoadContext.SkippedLinks`, `JsonOutput.SchemaVersion` is 1); the command count is 20 and the README summary says 14, so 21 and 15 are right; decision number 82 is free; the three golden inputs can give the verdicts Data row 5 names (`powerops-seed/v1` holds one Dataverse flow and one Dataverse canvas app with nothing unread, `flow-limits` holds an HTTP action and a Request trigger). Neither file holds a URL, GUID, email or person's name.

Open questions: 0. Questions for your admin: 0.

## Findings

### High

No findings.

### Medium

No findings.

### Low

#### R1. A mistyped environment id in an `only` policy drops the policy without a word
- Area: 13. Buildability (the fail-closed promise in Goal and Constraints)
- Finding: A policy with `scope: "only"` applies when the target id is in `environments`, compared ignoring case and nothing else. Data row 1 lets `environment.id` and each `environments[]` item carry leading or trailing spaces (only one non-space character is required), and `--environment` is trimmed while the snapshot values are not. An item that differs from the target id by a space, or by any typo, makes the policy non-applicable, so it is ignored and the result can be `permitted`. Risks names this for connector ids but not for environment ids.
- Suggested fix: Reject leading and trailing whitespace on `environment.id` and `environments[]` items in the schema and in `DlpSnapshot` (or trim both sides before comparing), with one test. Name the remaining typo risk in Risks and in the `## dlp` section, and consider printing the count of policies ignored as non-applicable so a reader can spot a dropped one.
- Resolution: accepted

#### R2. A YAML-layout solution can never be `permitted`, and the plan doesn't say so
- Area: 9. Testability
- Finding: `InventoryReport` adds its YAML not-read line to every solution loaded from the YAML layout, and Data row 2 turns every `notRead` line into an overall `incomplete` reason. So `dlp` exits `1` for every YAML-layout solution, whatever the policies. Risks lists the causes of `incomplete` but not this one, the docs list in Done 6 names the YAML layout only for the display path, and Data row 5 has no test of it.
- Suggested fix: Add the YAML layout to the `incomplete` causes in Risks and to the `## dlp` section of `docs/COMMANDS.md`, and add one CLI or evaluator test that a YAML-layout solution reports `incomplete` with that reason.
- Resolution: accepted

#### R3. What a `scope: "unknown"` policy still evaluates is left to the reader
- Area: 13. Buildability
- Finding: In Data row 2 the scope-unknown bullet marks the resource `incomplete`, and the next bullet starts "Otherwise", so the group rules (blocked, mixed groups, null default group) are skipped for that policy. The `unsupported` bullet and the precedence bullet (`prohibited` > `incomplete` > `permitted` per applicable policy) follow without that word, so it is unclear whether a scope-unknown policy that blocks a used connector reports `incomplete` or `prohibited`, and whether its `unsupported` reasons are added. Data row 5 tests only the `incomplete` case.
- Suggested fix: State in one line that a scope-unknown policy yields only its `scope unknown` reason and the verdict `incomplete` (no group, blocked or `unsupported` evaluation), or the opposite, and add the test: a scope-unknown policy that lists a used connector as blocked.
- Resolution: accepted

#### R4. Two schema-and-parser edges are in neither parity list
- Area: 9. Testability
- Finding: (a) `source` and `unsupported[].kind` are bounded by `string.Length` in the parser, which counts UTF-16 units, while a JSON Schema length counts characters; a value of characters outside the basic plane can pass the schema and fail the parser, and the "rejected by both" list treats length as shared. (b) `capturedAt` allows any number of fractional-second digits in the pattern, and the plan does not say whether a value with more than seven digits parses; it is in neither the accepted nor the parser-only list.
- Suggested fix: Either bound both in the schema and the parser the same way (for example, at most seven fractional digits), or add both cases to the parser-only list in Data row 5 with a test each.
- Resolution: accepted
