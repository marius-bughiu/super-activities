#!/usr/bin/env bash
set -euo pipefail

fail() { printf '%s\n' "$1" >&2; exit 1; }

unset CDPATH
cd -P -- "$GITHUB_WORKSPACE"
repository=$PWD
[[ -n ${SUPER_PROJECT:-} && $SUPER_PROJECT != - ]] || fail 'Specify a project directory.'
project=$(cd -P -- "$SUPER_PROJECT" 2>/dev/null && pwd -P) || fail 'Cannot open the project directory.'
[[ $project == "$repository" || $project == "$repository/"* ]] || fail 'Use a project inside the checkout.'
[[ -f "$project/project.json" ]] || fail 'The project directory must contain project.json.'
[[ ${SUPER_CATEGORY:-} =~ ^[a-zA-Z0-9._:/-]{1,128}$ ]] || fail 'Provide a stable project category.'
[[ ${SUPER_UPLOAD-true} == true || ${SUPER_UPLOAD-true} == false ]] || fail 'Set upload to true or false.'
policy=${SUPER_POLICY:-unknown}
[[ $policy != -* && $policy =~ ^[a-zA-Z0-9._:-]{1,128}$ ]] || fail 'Use a short label for the effective policy.'

# A compiler subprocess may run from a different directory.
input_file() {
    [[ $1 != -* && -f $1 ]] || fail "Check $2."
    case $1 in
        /*|[a-zA-Z]:[\\/]*) printf '%s' "$1" ;;
        *) printf '%s/%s' "$repository" "$1" ;;
    esac
}

args=(rpa analyze "$project" --log-level info --output json)
if [[ -n ${SUPER_NUGET:-} ]]; then
    config=$(input_file "$SUPER_NUGET" configFile)
    args+=(--exclude-configured-sources --nuget-sources-config-path "$config")
fi
if [[ -n ${SUPER_GOVERNANCE:-} ]]; then
    governance=$(input_file "$SUPER_GOVERNANCE" governanceFile)
    reader=${SUPER_GOVERNANCE_TYPE:-AutomationOps}
    case "$reader" in
        AutomationOps|Studio|Default) ;;
        *) fail 'Check governanceFileType.' ;;
    esac
    args+=(--governance-file-path "$governance" --governance-file-type "$reader")
fi

export UIPATH_CLI_DISABLE_VERSION_SYNC=1
version=$(uip --version 2>/dev/null) || fail 'Install the pinned UiPath CLI.'
[[ ${version%$'\r'} == 1.208.0 ]] || fail 'Expected UiPath CLI 1.208.0.'
temp=$(cd -P -- "$RUNNER_TEMP" && pwd -P)
work=$(mktemp -d "$temp/super-sarif.XXXXXXXX")
trap 'rm -f -- "$work/analysis.json"' EXIT
report="$work/workflow.sarif"

# Keep raw diagnostics, project details and runner commands out of the log.
# Without --stop-on-rule-violation, findings still yield a successful analysis.
(
    unset GITHUB_OUTPUT GITHUB_ENV GITHUB_PATH GITHUB_STEP_SUMMARY GITHUB_STATE
    uip "${args[@]}" > "$work/analysis.json" 2>/dev/null || fail 'UiPath analysis failed. Check dependencies and policy.'
    super sarif "$project" --input "$work/analysis.json" --repository "$repository" \
        --output "$report" --policy "$policy" >/dev/null 2>&1 || fail 'SARIF conversion failed.'
)
[[ -s $report ]] || fail 'Super CLI did not write SARIF.'
# The upload action runs in native Node, outside Git Bash's path translation.
if [[ ${RUNNER_OS:-} == Windows ]]; then report=$(cygpath -m "$report"); fi
printf 'sarif=%s\n' "$report" >> "$GITHUB_OUTPUT"
