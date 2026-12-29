#!/usr/bin/env bash
# Both CI routes may use an older engine. Never follow a linked root or silently drop a test subtree.
set -euo pipefail

for path in "$1" "$2"; do
  while [[ "$path" != / && "$path" == */ ]]; do path="${path%/}"; done
  if [[ -L "$path" ]]; then exit 3; fi
done

# Leave missing input and usage errors to the CLI. Prune the same build folders as discovery.
if [[ -d "$2" ]]; then
  root="$2"
  if [[ "$root" != /* ]]; then root="$PWD/$root"; fi
  first="$(find -P "$root" -mindepth 1 \
    \( -iname .git -o -iname bin -o -iname obj -o -iname node_modules \) -prune -o \
    -type l -print -quit)" || exit 3
  if [[ -n "$first" ]]; then exit 3; fi
fi
