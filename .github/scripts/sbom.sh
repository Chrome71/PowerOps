#!/usr/bin/env bash
# Usage: sbom.sh [<output.cdx.json>]
# Generates a deterministic offline CycloneDX 1.5 JSON SBOM from the committed NuGet lock files
# (src/PowerOps.Cli/packages.lock.json and src/PowerOps.Core/packages.lock.json) and Directory.Build.props.
set -euo pipefail

fail() {
  echo "::error::$1" >&2
  exit 1
}

out="${1:-powerops.cdx.json}"
[ -f Directory.Build.props ] || fail "run sbom.sh from the repository root"
[ -f src/PowerOps.Cli/packages.lock.json ] || fail "missing src/PowerOps.Cli/packages.lock.json"
[ -f src/PowerOps.Core/packages.lock.json ] || fail "missing src/PowerOps.Core/packages.lock.json"

version="$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' Directory.Build.props | head -n 1)"
[ -n "$version" ] || fail "could not read <Version> from Directory.Build.props"

jq -s --arg version "$version" '
  [
    .[]
    | .dependencies["net10.0"] // {}
    | to_entries[]
    | select(.value.type != "Project" and (.value.resolved | type == "string"))
    | {
        type: "library",
        name: .key,
        version: .value.resolved,
        purl: ("pkg:nuget/" + .key + "@" + .value.resolved),
        scope: (if .value.type == "Direct" then "required" else "optional" end),
        properties: (
          if (.value.contentHash | type == "string") and (.value.contentHash | length > 0)
          then [{ name: "nuget:contentHash", value: .value.contentHash }]
          else [] end
        )
      }
  ]
  | unique_by(.purl)
  | sort_by([(.name | ascii_downcase), .version])
  | {
      bomFormat: "CycloneDX",
      specVersion: "1.5",
      version: 1,
      metadata: {
        component: {
          type: "application",
          name: "PowerOps",
          version: $version,
          licenses: [{ license: { id: "Apache-2.0" } }]
        }
      },
      components: .
    }
' src/PowerOps.Cli/packages.lock.json src/PowerOps.Core/packages.lock.json > "$out"
