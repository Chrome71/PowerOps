#!/usr/bin/env bash
# Posts the Markdown in PO_COMMENT as one pull request comment, or updates the one from an earlier run.
# Inputs come only from the environment: PO_COMMENT, PO_FORK (true or false), PO_PR, GITHUB_REPOSITORY,
# GITHUB_STEP_SUMMARY, GH_TOKEN (read by gh) and, optionally, RUNNER_TEMP. It always exits 0: a comment that cannot be posted is a warning.
set -euo pipefail

# Count and cut bytes, whatever the locale (BSD tools reject a cut that ends inside a character).
export LC_ALL=C

if [ ! -f "$PO_COMMENT" ]; then
  exit 0
fi

marker='<!-- powerops -->'
body="$(mktemp)"
trap 'rm -f "$body"' EXIT
{ printf '%s\n' "$marker"; cat "$PO_COMMENT"; } > "$body"

in_summary=0
to_summary() {
  if [ "$in_summary" -eq 0 ]; then
    # plan.sh already wrote the plan to the summary; the diff is only ever written here.
    if [ -z "${RUNNER_TEMP:-}" ] || [ ! -e "$RUNNER_TEMP/powerops-plan-in-summary" ]; then
      cat "$PO_COMMENT" >> "$GITHUB_STEP_SUMMARY"
    fi
    in_summary=1
  fi
}

# A fork's token is read-only.
if [ "$PO_FORK" = "true" ]; then
  to_summary
  exit 0
fi

# shortcut: GitHub documents no comment size limit, so 65000 bytes is a cautious guess; raise it if GitHub documents one.
if [ "$(wc -c < "$body")" -gt 65000 ]; then
  to_summary
  # Its start, cut to whole lines (sed drops the last, possibly cut, line and so any cut UTF-8 character), then a note; the summary has all of it.
  # A cut with no line end is one line: only the character the cut split is dropped, as summary.sh does.
  cut="$(mktemp)"
  trap 'rm -f "$body" "$cut"' EXIT
  head -c 60000 "$PO_COMMENT" > "$cut"
  { printf '%s\n' "$marker"
    if [ "$(tr -cd '\n' < "$cut" | wc -c | tr -d ' ')" -gt 0 ]; then
      sed '$d' "$cut"
    else
      # Trailing continuation bytes (128-191) and their lead byte, unless the lead byte's length says the character is whole.
      drop=0
      for b in $(tail -c 4 "$cut" | od -An -v -tu1 | awk '{ for (i = NF; i >= 1; i--) print $i }'); do
        if [ "$b" -lt 128 ]; then break; fi
        drop=$((drop + 1))
        if [ "$b" -ge 192 ]; then
          need=2; if [ "$b" -ge 224 ]; then need=3; fi; if [ "$b" -ge 240 ]; then need=4; fi
          if [ "$drop" -eq "$need" ]; then drop=0; fi
          break
        fi
      done
      head -c $(($(wc -c < "$cut") - drop)) "$cut"
    fi
    printf '\n_The PowerOps report is too long for a comment; this is its start, and the whole report is in the job summary of this run._\n'; } > "$body"
fi

# The first comment by the bot that starts with the marker (gh applies the filter to each page).
filter='.[] | select(.user.login == "github-actions[bot]" and ((.body // "") | startswith("<!-- powerops -->"))) | .id'

post() {
  local id
  id="$(gh api --paginate "repos/$GITHUB_REPOSITORY/issues/$PO_PR/comments" --jq "$filter" | sed -n 1p)" || return 1
  if [ -n "$id" ]; then
    gh api -X PATCH "repos/$GITHUB_REPOSITORY/issues/comments/$id" -F "body=@$body" > /dev/null
  else
    gh api "repos/$GITHUB_REPOSITORY/issues/$PO_PR/comments" -F "body=@$body" > /dev/null
  fi
}

if ! post; then
  echo "::warning::The PowerOps comment could not be posted (the token may be read-only); the report is in the job summary."
  to_summary
fi
