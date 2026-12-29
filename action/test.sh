#!/usr/bin/env bash
# Runs `powerops test` for the action. Inputs come only from the environment:
# PO_DLL, PO_PATH, PO_TESTS, PO_REDACT, GITHUB_OUTPUT, GITHUB_STEP_SUMMARY and GITHUB_WORKSPACE.
# It writes the report to the job summary (through summary.sh, which keeps it under the 1 MiB limit) and, on exit 1, one error annotation per test file that did not pass.
# It records the exit code in the step output and always exits 0; the last step of the action fails the job.
set -euo pipefail
umask 077

report="$(mktemp)"
json="$(mktemp)"
stderr="$(mktemp)"
trap 'rm -f "$report" "$json" "$stderr"' EXIT

scripts="$(dirname "$0")"
# Older pinned CLIs can silently omit linked cases or an unreadable subdirectory.
if ! bash "$scripts/check-test-inputs.sh" "$PO_PATH" "$PO_TESTS" 2>/dev/null; then
  echo "exit-code=3" >> "$GITHUB_OUTPUT"
  printf '## Flow tests\n\nLinked or unreadable inputs prevented complete discovery.\n' >> "$GITHUB_STEP_SUMMARY"
  exit 0
fi

code=0
# The CLI's detailed test report includes arbitrary inputs, outputs and expression text.
# Publish only verified counts, case positions and the fixed outcome vocabulary.
if [ "${PO_REDACT:-}" != "false" ]; then
  dotnet "$PO_DLL" test "$PO_PATH" --tests "$PO_TESTS" --format json --out "$json" >/dev/null 2>"$stderr" || code=$?
  # Never discard a skipped-input note behind a successful exit.
  if [ "$code" = 0 ] && [ -s "$stderr" ]; then code=3; fi
  case "$code" in
    0 | 1)
      if jq -es --argjson exit "$code" -f "$scripts/test-results.jq" "$json" >"$report" 2>/dev/null; then
        jq -r '.counts | "## Flow tests\n\n\(.passed) passed, \(.failed) failed, \(.unmocked) unmocked, \(.unsupported) unsupported.\n\nRun powerops test privately for case details."' "$report" >> "$GITHUB_STEP_SUMMARY"
        jq -r '.outcomes | to_entries[] | select(.value != "passed")
          | "::error title=Flow test \(.value)::Case \(.key + 1) in report order. Run powerops test privately for details."' "$report"
      else
        code=3
        printf '## Flow tests\n\nThe test report could not be verified. Run powerops test privately for details.\n' >> "$GITHUB_STEP_SUMMARY"
      fi
      ;;
    *) printf '## Flow tests\n\nThe tests could not run (exit code %s). Run powerops test privately for details.\n' "$code" >> "$GITHUB_STEP_SUMMARY" ;;
  esac
  echo "exit-code=$code" >> "$GITHUB_OUTPUT"
  exit 0
fi

# Explicit full detail. Preserve the Markdown, file annotations and workflow escaping.
dotnet "$PO_DLL" test "$PO_PATH" --tests "$PO_TESTS" --format markdown --out "$report" 2>"$stderr" || code=$?
# A pull request, also from a fork, controls the test files, and a log line that starts with :: is a workflow command.
# So only powerops' own error: and note: lines reach the log; it keeps each message on its line.
grep -E '^(error|note):' "$stderr" || true
if [ "$code" = 0 ] && [ -s "$stderr" ]; then code=3; fi

case "$code" in
  0 | 1)
    if [ -s "$report" ]; then
      bash "$(dirname "${BASH_SOURCE[0]}")/summary.sh" < "$report"
    else
      echo "::warning::powerops test wrote no report (exit code $code)"
      if [ "$code" = 0 ]; then code=3; fi
    fi
    ;;
  *) printf '## Flow tests\n\nThe tests could not run (exit code %s). See the job log.\n' "$code" >> "$GITHUB_STEP_SUMMARY" ;;
esac
echo "exit-code=$code" >> "$GITHUB_OUTPUT"

if [ "$code" = 1 ]; then
  # Annotations name the test file from the repository root: the tests folder, then the file's path inside it.
  dir="${PO_TESTS//\\//}"
  workspace="${GITHUB_WORKSPACE//\\//}"
  if [ "$dir" = "$workspace" ]; then dir=""; else dir="${dir#"$workspace"/}"; fi
  dir="${dir#./}"
  dir="${dir%/}"
  if [ "$dir" = "." ] || [ -z "$dir" ]; then dir=""; else dir="$dir/"; fi
  # The same tests give the same exit code and errors (logged above), so 1 is expected here; anything else means there is no report to read.
  json_code=0
  dotnet "$PO_DLL" test "$PO_PATH" --tests "$PO_TESTS" --format json --out "$json" 2>/dev/null || json_code=$?
  if [ "$json_code" != 1 ] || [ ! -s "$json" ] || ! jq -r --arg dir "$dir" '
      def data: gsub("%"; "%25") | gsub("\r"; "%0D") | gsub("\n"; "%0A");
      def prop: data | gsub(":"; "%3A") | gsub(","; "%2C");
      def value: tojson | if length > 300 then .[0:300] + "…" else . end;
      .tests[] | select(.result != "passed")
      | ([.message // empty]
         + [.assertions[] | select(.passed | not)
            | "assertion \(.index), \(.description): "
              + if has("actual") then "expected \(.expected | value), got \(.actual | value)" + (if .message then " (\(.message))" else "" end)
                else .message // "expected \(.expected | value)" end]) as $detail
      | "::error file=\($dir + .file | prop),title=\("Flow test " + .result | prop)::\(.flow + ": " + ($detail | join("; ")) | data)"' "$json" | tr -d '\r'; then
    echo "::warning::the annotations could not be written; the job summary has the report"
  fi
fi
