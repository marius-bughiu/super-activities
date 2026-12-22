#!/usr/bin/env bash
# Run from the repository root with Mike Farah's yq v4.
set -euo pipefail

workflow=.github/workflows/release.yml
# Job order in YAML has no effect. Every other job must wait for the sole entry point.
yq -e '
  ([.jobs[] | select((.needs // [] | length) == 0)] | length) == 1 and
  (.jobs.resolve.needs == null) and
  (.jobs.resolve.if == null) and
  (.jobs.resolve.steps[0].id == "resolve") and
  (.jobs.resolve.steps[0].if == null)
' "$workflow" >/dev/null || { echo "Tag validation must run first, before checkout." >&2; exit 1; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
pattern=$(yq -er '.jobs.resolve.env.SEMVER_PATTERN' "$workflow")
yq -er '.jobs.resolve.steps[0].run' "$workflow" > "$work/resolve.sh"
cd "$work"

# Supply the expected package and version for valid cases. Rejections must set no outputs.
check() {
  local ref=main input='' status=0
  if [[ $1 == push ]]; then ref=$2; else input=$2; fi
  : > outputs
  env -i PATH="$PATH" EVENT_NAME="$1" REF_NAME="$ref" INPUT_PACKAGE="$input" \
    SEMVER_PATTERN="$pattern" GITHUB_OUTPUT=outputs bash resolve.sh > log 2>&1 || status=$?
  if [[ $# == 4 ]]; then
    printf 'package=%s\nversion=%s\n' "$3" "$4" > expected
    if [[ $status == 0 ]] && diff -u expected outputs; then return; fi
  elif [[ $status == 1 && ! -s outputs ]] && grep -q '^::error::' log; then
    return
  fi
  echo "Unexpected release validation result for $1 '$2' (exit $status)." >&2
  cat log >&2
  exit 1
}

for package in M.Super.Activities M.Super.Extensions M.Super.AppInsights.Activities; do
  check push "$package-v1.2.3" "$package" 1.2.3
  check push "$package-v1.2.3-rc.1" "$package" 1.2.3-rc.1
  check workflow_dispatch "$package" "$package" ''
done
for version in '' 1.2 01.2.3 1.2.3-rc.01 1.2.3-rc..1 1.2.3+build; do
  check push "M.Super.Extensions-v$version"
done
check push M.Super.Unknown-v1.2.3
check push MxSuperxExtensions-v1.2.3
check workflow_dispatch M.Super.Unknown
check workflow_dispatch ''
echo "Release tag and manual package validation passed."
