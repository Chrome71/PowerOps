#!/usr/bin/env bash
# Usage: check-pac-doc-drift.sh <pac.doc.json> [<docs/HANDOFF.md>]
# Offline ECO-0050 preview-group write-verb drift checker.
# Supports both the real shipped pac.doc.json top-level array schema and wrapped object fixtures.
# Fails closed (exit 1) when any preview command group exposes a non-read-only verb not covered
# by a deny glob (`mcp__pac-cli__<group>_*`) or exact deny (`mcp__pac-cli__<group>_<verb>`) inside
# the fenced JSON `permissions.deny` block of docs/HANDOFF.md, or when the input JSON is empty/malformed.
set -euo pipefail

fail() {
  echo "::error::$1" >&2
  exit 1
}

doc_file="${1:-}"
handoff_file="${2:-docs/HANDOFF.md}"
[ -n "$doc_file" ] && [ -f "$doc_file" ] || fail "usage: check-pac-doc-drift.sh <pac.doc.json> [<handoff.md>]"
[ -f "$handoff_file" ] || fail "handoff file not found: $handoff_file"

# Extract `permissions.deny` entries strictly from fenced ```json code blocks in docs/HANDOFF.md.
blocks_tmp="$(mktemp -d)"
trap 'rm -rf "$blocks_tmp"' EXIT
awk -v outdir="$blocks_tmp" '
  /^```json[[:space:]]*$/ { in_json = 1; n++; file = outdir "/b" n ".json"; next }
  /^```[[:space:]]*$/ { if (in_json) { close(file); in_json = 0 }; next }
  in_json { print > file }
' "$handoff_file"

shopt -s nullglob
block_files=("$blocks_tmp"/b*.json)
shopt -u nullglob
if [ "${#block_files[@]}" -eq 0 ]; then
  denied_entries='[]'
else
  denied_entries="$(jq -s '[ .[] | .permissions.deny? // [] | .[] | select(type == "string") ] | unique' "${block_files[@]}")"
fi

denied_groups="$(jq -c '[ .[] | select(test("^mcp__pac-cli__[a-z0-9-]+_\\*$")) | sub("^mcp__pac-cli__"; "") | sub("_\\*$"; "") ] | unique' <<< "$denied_entries")"
denied_exact="$(jq -c '[ .[] | select(test("^mcp__pac-cli__[a-z0-9-]+_[a-z0-9-]+$")) | sub("^mcp__pac-cli__"; "") ] | unique' <<< "$denied_entries")"

violations="$(jq -s -r --argjson deniedGroups "$denied_groups" --argjson deniedExact "$denied_exact" '
  if length != 1 then error("pac.doc.json must contain exactly one JSON document") else .[0] end
  | def is_preview($obj):
      (($obj.isPreview // $obj.preview // false) == true)
      or ((($obj.help // $obj.description // "") | tostring) | test("\\(preview\\)|\\bpreview\\b"; "i"));
  def is_readonly_verb($v):
      ($v | ascii_downcase) | test("^(list|get|show|who|status|check|view|help|describe|version|search|find|fetch|export|inspect|validate|doctor|summary|info|read|query)(-|$)");
  # Local-only CLI preview groups not exposed on the pac MCP server (pac code is gated in ImportCall; power-fx is local REPL).
  def cli_only_groups: ["code", "power-fx"];
  def flatten_verbs($prefix; $parentPreview):
      if type != "array" then []
      else [
        .[]
        | if type == "string" then
            { name: (if $prefix == "" then . else "\($prefix)_\(.)" end), preview: $parentPreview }
          elif type == "object" and (.name | type == "string") then
            (if $prefix == "" then .name else "\($prefix)_\(.name)" end) as $full
            | (is_preview(.) or $parentPreview) as $p
            | if (.verbs | type == "array") and ((.verbs | length) > 0) then
                (.verbs | flatten_verbs($full; $p))[]
              else
                { name: $full, preview: $p }
              end
          else empty
          end
      ]
      end;
  def extract_groups:
      (if type == "array" then .
       elif (type == "object") and (.verbs | type == "array") then .verbs
       elif (type == "object") and (.commands | type == "array") then .commands
       else error("unrecognized pac.doc.json schema")
       end)
      | [ .[]
          | select(type == "object" and (.name | type == "string"))
          | (is_preview(.)) as $gp
          | {
              group: .name,
              preview: $gp,
              verbs: ((.verbs // []) | flatten_verbs(""; $gp))
            }
        ];

  (extract_groups) as $groups
  | if ($groups | length) == 0 then error("pac.doc.json contains no command groups") else . end
  | $groups[]
  | select(.preview == true)
  | .group as $g
  | select((cli_only_groups | index($g)) == null)
  | select(($deniedGroups | index($g)) == null)
  | .verbs[]
  | .name as $v
  | select(($deniedExact | index("\($g)_\($v)")) == null)
  | select((is_readonly_verb($v)) | not)
  | "\($g) \($v)"
' "$doc_file")" || fail "failed to parse $doc_file"

if [ -n "$violations" ]; then
  while IFS= read -r line; do
    [ -n "$line" ] && echo "::error::uncovered preview write/unknown verb in pac.doc.json: $line (add mcp__pac-cli__${line%% *}_* or exact deny to docs/HANDOFF.md)" >&2
  done <<< "$violations"
  exit 1
fi
