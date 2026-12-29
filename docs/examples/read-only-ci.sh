#!/usr/bin/env bash
# Run from a trusted tools checkout. Arguments are absolute paths to the tool, solution and tests.
set -euo pipefail
umask 077
if [[ $# != 3 || "$1" != /* || "$2" != /* || "$3" != /* || ! -x "$1" ]]; then
  echo 'Pass the absolute paths of an installed PowerOps tool, a solution and a tests folder.' >&2
  exit 2
fi
scripts="$(dirname "$0")/../../action"
scratch="$(mktemp -d)"
trap 'rm -f "$scratch"/{analysis,tests,diagnostics,counts}; rmdir "$scratch"' EXIT
incomplete() {
  echo 'Checks incomplete. Inspect the inputs privately before accepting this build.' >&2
  exit 3
}
bash "$scripts/check-test-inputs.sh" "$2" "$3" 2>/dev/null || incomplete

# The raw CLI reports and diagnostics are private. A link or other coverage note prevents a green check.
code=0
"$1" analyze --format json --fail-on error -- "$2" >"$scratch/analysis" 2>"$scratch/diagnostics" || code=$?
if [[ "$code" -gt 1 ]]; then echo "Analysis could not run (exit $code)." >&2; exit "$code"; fi
[[ ! -s "$scratch/diagnostics" ]] || incomplete
jq -es --argjson exit "$code" '
  select(length == 1) | .[0]
  | select(.schemaVersion == 1 and (.solutions | type == "array" and length > 0))
  | select(all(.solutions[]; .notChecked == [] and (.findings | type == "array")
    and all(.findings[]; .severity | IN("warning","error"))))
  | [.solutions[].findings[].severity] as $levels
  | ($levels | map(select(. == "error")) | length) as $errors
  | select(.summary == {solutions:(.solutions | length), errors:$errors,
      warnings:(($levels | length) - $errors), baselined:0})
  | select(($exit == 0) == ($errors == 0))
  | .summary
' "$scratch/analysis" >"$scratch/counts" 2>/dev/null || incomplete
jq -r '"Analysis returned \(.errors) errors and \(.warnings) warning(s)."' "$scratch/counts"
if [[ "$code" == 1 ]]; then echo 'Flow tests were not attempted.'; exit 1; fi

"$1" test --format json --tests "$3" -- "$2" >"$scratch/tests" 2>"$scratch/diagnostics" || code=$?
if [[ "$code" -gt 1 ]]; then echo "Flow tests could not run (exit $code)." >&2; exit "$code"; fi
[[ ! -s "$scratch/diagnostics" ]] || incomplete
jq -es --argjson exit "$code" -f "$scripts/test-results.jq" "$scratch/tests" >"$scratch/counts" 2>/dev/null || incomplete
jq -r '.counts | "Flow tests returned \(.passed) passed, \(.failed) failed, \(.unmocked) unmocked and \(.unsupported) unsupported."' "$scratch/counts"
exit "$code"
