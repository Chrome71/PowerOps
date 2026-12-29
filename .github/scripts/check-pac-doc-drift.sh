#!/usr/bin/env bash
# Usage: check-pac-doc-drift.sh <pac.doc.json> [<docs/HANDOFF.md>]
# Offline ECO-0050 preview-group write-verb drift checker.
# Fails closed (exit 1) when any preview command group in pac.doc.json exposes a non-read-only
# verb and is not covered by a deny glob (`mcp__pac-cli__<group>_*`) in docs/HANDOFF.md, or when
# the input JSON is unreadable or holds no command groups.
set -euo pipefail

fail() {
  echo "::error::$1" >&2
  exit 1
}

doc_file="${1:-}"
handoff_file="${2:-docs/HANDOFF.md}"
[ -n "$doc_file" ] && [ -f "$doc_file" ] || fail "usage: check-pac-doc-drift.sh <pac.doc.json> [<handoff.md>]"
[ -f "$handoff_file" ] || fail "handoff file not found: $handoff_file"

denied_json="$(grep -oE 'mcp__pac-cli__[a-z0-9-]+_\*' "$handoff_file" \
  | sed -E 's/^mcp__pac-cli__//; s/_\*$//' \
  | sort -u \
  | jq -R -s 'split("\n") | map(select(length > 0))')"

violations="$(jq -r --argjson denied "$denied_json" '
  def is_readonly_verb($v):
    ($v | ascii_downcase) | test("^(list|get|show|who|status|check|view|help|describe|version|search|find|fetch|inspect|validate|doctor|summary|info|read)(-|$)");
  def extract_groups:
    if (type == "object") and (.verbs | type == "array") then
      [ .verbs[]
        | select(type == "object" and (.name | type == "string"))
        | {
            group: .name,
            preview: ((.isPreview // .preview // false) == true),
            verbs: [
              (.verbs // [])[]
              | if type == "string" then { name: ., preview: false }
                elif type == "object" and (.name | type == "string") then { name: .name, preview: ((.isPreview // .preview // false) == true) }
                else empty end
            ]
          }
      ]
    elif (type == "object") and (.commands | type == "array") then
      [ .commands[]
        | select(type == "object" and (.name | type == "string"))
        | {
            group: .name,
            preview: ((.isPreview // .preview // false) == true),
            verbs: [
              (.verbs // [])[]
              | if type == "string" then { name: ., preview: false }
                elif type == "object" and (.name | type == "string") then { name: .name, preview: ((.isPreview // .preview // false) == true) }
                else empty end
            ]
          }
      ]
    else error("unrecognized pac.doc.json schema")
    end;

  (extract_groups) as $groups
  | if ($groups | length) == 0 then error("pac.doc.json contains no command groups") else . end
  | $groups[]
  | select(.preview == true or any(.verbs[]; .preview == true))
  | .group as $g
  | select(($denied | index($g)) == null)
  | .verbs[]
  | select((is_readonly_verb(.name)) | not)
  | "\($g) \(.name)"
' "$doc_file")" || fail "failed to parse $doc_file"

if [ -n "$violations" ]; then
  while IFS= read -r line; do
    [ -n "$line" ] && echo "::error::uncovered preview write/unknown verb in pac.doc.json: $line (add mcp__pac-cli__${line%% *}_* to docs/HANDOFF.md)" >&2
  done <<< "$violations"
  exit 1
fi
