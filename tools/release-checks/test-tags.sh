#!/usr/bin/env bash
# Run from the repository root with Mike Farah's yq v4.
set -euo pipefail

workflow=.github/workflows/release.yml
python3 -B tools/release-checks/manifest.py
packages="$(yq -er '.packages | keys | .[]' .github/release.json)"
diff -u <(printf '%s\ntrain\n' "$packages") <(yq -er '.on.workflow_dispatch.inputs.package.options[]' "$workflow")
diff -u <(sed 's/$/-v*/' <<< "$packages") <(yq -er '.on.push.tags[]' "$workflow")
yq -e '
  (.concurrency.group == "super-nuget-release") and (.concurrency.queue == "max") and
  (.concurrency.cancel-in-progress != true) and (.on.workflow_dispatch.inputs.publish.default == false)
' "$workflow" >/dev/null || { echo "Keep one release queue and opt-in train publication." >&2; exit 1; }

# The dry run must not create public attestations. Keep signing and release writes separate.
yq -e '
  ([.jobs | to_entries[] | select(.value.permissions.attestations == "write" or
     .value.permissions.artifact-metadata == "write") | .key] | join(",") == "attest") and
  (.jobs.attest.permissions.attestations == "write") and
  (.jobs.attest.permissions.artifact-metadata == "write") and
  (.jobs.attest.permissions.id-token == "write") and
  (.jobs.attest.permissions.contents == "read") and
  (.jobs.attest.needs | join(",") == "build,publish") and
  (.jobs.verify.needs == "attest") and (.jobs.github-release.needs == "verify") and
  ([.jobs.attest.steps[].uses | select(. != null and test("^actions/attest@"))] | length == 2) and
  ([.jobs.attest.steps[].uses | select(. != null and test("^actions/checkout@"))] | length == 0)
' "$workflow" >/dev/null || { echo "Expected isolated release-only attestations and verification." >&2; exit 1; }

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
  local ref=${dispatch_ref:-main} kind=${dispatch_kind:-branch} input='' status=0
  if [[ $1 == push ]]; then ref=$2; kind=tag; else input=$2; fi
  : > outputs
  env -i PATH="$PATH" EVENT_NAME="$1" REF_NAME="$ref" REF_TYPE="$kind" \
    INPUT_PACKAGE="$input" INPUT_PUBLISH="${publish:-false}" \
    SEMVER_PATTERN="$pattern" GITHUB_OUTPUT=outputs bash resolve.sh > log 2>&1 || status=$?
  if [[ $# == 4 ]]; then
    printf 'package=%s\nversion=%s\n' "$3" "$4" > expected
    if [[ $status == 0 ]] && diff -u expected outputs; then return; fi
  elif [[ $status == 1 && ! -s outputs ]] && grep -q '^::error::' log; then
    return
  fi
  echo "Unexpected release validation result for $1 '$2' on $kind '$ref' (exit $status)." >&2
  cat log >&2
  exit 1
}

while IFS= read -r package; do
  check push "$package-v1.2.3" "$package" 1.2.3
  check push "$package-v1.2.3-rc.1" "$package" 1.2.3-rc.1
  check workflow_dispatch "$package" "$package" ''
  publish=true dispatch_kind=tag dispatch_ref="$package-v2.0.0" check workflow_dispatch train train ''
  publish=true dispatch_kind=tag dispatch_ref="$package-v2.0.0" check workflow_dispatch "$package"
  publish=true dispatch_kind=branch dispatch_ref="$package-v2.0.0" check workflow_dispatch train
done <<< "$packages"
for version in '' 1.2 01.2.3 1.2.3-rc.01 1.2.3-rc..1 1.2.3+build; do
  check push "M.Super.Extensions-v$version"
done
check push M.Super.Unknown-v1.2.3
check push MxSuperxExtensions-v1.2.3
check workflow_dispatch M.Super.Unknown
check workflow_dispatch ''
check workflow_dispatch train train ''
publish=true check workflow_dispatch train
publish=true dispatch_kind=tag dispatch_ref=M.Super.Unknown-v1.2.3 check workflow_dispatch train
publish=true dispatch_kind=tag dispatch_ref=M.Super.Extensions-v1.2 check workflow_dispatch train
echo "Release tag, package and train validation passed."
