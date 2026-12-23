#!/usr/bin/env bash
set -euo pipefail

action=$(cd -- "$(dirname -- "$0")/../../.github/actions/super-sarif" && pwd -P)
grep -Fq "if: inputs.upload == 'true'" "$action/action.yml"
grep -Eq 'uses: github/codeql-action/upload-sarif@[0-9a-f]{40} ' "$action/action.yml"

work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
work=$(cd -P -- "$work" && pwd -P)
export GITHUB_WORKSPACE="$work/checkout" GITHUB_OUTPUT="$work/step-output" RUNNER_TEMP="$work/temp"
export SUPER_PROJECT='Orders $(false) & batch' SUPER_CATEGORY=super/Orders SUPER_UPLOAD=false
mkdir -p "$work/bin" "$GITHUB_WORKSPACE/$SUPER_PROJECT" "$RUNNER_TEMP"
printf '{}\n' > "$GITHUB_WORKSPACE/$SUPER_PROJECT/project.json"
printf '<configuration/>\n' > "$GITHUB_WORKSPACE/private feeds.config"
printf '{}\n' > "$GITHUB_WORKSPACE/RuleConfig.json"

cat > "$work/bin/uip" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
[[ $UIPATH_CLI_DISABLE_VERSION_SYNC == 1 ]]
if [[ $1 == --version ]]; then printf '%s\r\n' "${TEST_VERSION:-1.208.0}"; exit; fi
[[ -z ${GITHUB_OUTPUT:-} ]]
[[ $1 == rpa && $2 == analyze && $3 == "$GITHUB_WORKSPACE/$SUPER_PROJECT" ]]
[[ $4 == --log-level && $5 == info && $6 == --output && $7 == json ]]
shift 7
if [[ -n ${SUPER_NUGET:-} ]]; then
    [[ $1 == --exclude-configured-sources && $2 == --nuget-sources-config-path && $3 == "$GITHUB_WORKSPACE/private feeds.config" ]]
    shift 3
fi
if [[ -n ${SUPER_GOVERNANCE:-} ]]; then
    [[ $1 == --governance-file-path && $2 == "$GITHUB_WORKSPACE/RuleConfig.json" && $3 == --governance-file-type && $4 == Studio ]]
    shift 4
fi
[[ $# == 0 ]]
echo '::error::private-marker' >&2
echo '{"Result":"Success","Code":"Analyze","Data":{"Success":true,"Findings":[]}}'
exit "${TEST_ANALYZE:-0}"
STUB
cat > "$work/bin/super" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
[[ -z ${GITHUB_OUTPUT:-} && $# == 10 ]]
[[ $1 == sarif && $2 == "$GITHUB_WORKSPACE/$SUPER_PROJECT" && $3 == --input && -s $4 ]]
[[ $5 == --repository && $6 == "$GITHUB_WORKSPACE" && $7 == --output && ! -e $8 ]]
[[ $9 == --policy && ${10} == "${EXPECTED_POLICY:-unknown}" ]]
echo '::warning::private-marker'
if [[ ${TEST_CONVERT:-ok} == fail ]]; then exit 2; fi
if [[ ${TEST_CONVERT:-ok} == ok ]]; then echo '{"version":"2.1.0"}' > "$8"; fi
STUB
chmod +x "$work/bin/uip" "$work/bin/super"
export PATH="$work/bin:$PATH"

check() {
    : > "$GITHUB_OUTPUT"
    if bash "$action/convert.sh" > "$work/log" 2>&1; then
        [[ $1 == success ]] || { echo 'Unexpected conversion success'; exit 1; }
        report=$(sed -n 's/^sarif=//p' "$GITHUB_OUTPUT")
        [[ -s $report ]]
    else
        [[ $1 == failure && ! -s $GITHUB_OUTPUT ]] || { echo 'Unexpected conversion failure'; exit 1; }
    fi
    if grep -q 'private-marker' "$work/log"; then echo 'Leaked child logs'; exit 1; fi
    [[ -z $(find "$RUNNER_TEMP" -name analysis.json -print -quit) ]]
}

check success
first=$report
export SUPER_NUGET='private feeds.config' SUPER_GOVERNANCE=RuleConfig.json SUPER_GOVERNANCE_TYPE=Studio
check success
[[ $first != "$report" ]]
SUPER_NUGET="$GITHUB_WORKSPACE/private feeds.config" SUPER_GOVERNANCE="$GITHUB_WORKSPACE/RuleConfig.json" check success
SUPER_POLICY=tenant:Orders-v2 EXPECTED_POLICY=tenant:Orders-v2 check success
SUPER_CATEGORY='' check failure
SUPER_PROJECT=.. check failure
SUPER_UPLOAD=yes check failure
SUPER_POLICY='--unexpected flag' check failure
SUPER_POLICY='--studio' check failure
SUPER_GOVERNANCE_TYPE=bad check failure
SUPER_NUGET='--ignored-rules' check failure
TEST_VERSION=9.9.9 check failure
TEST_ANALYZE=1 check failure
TEST_CONVERT=fail check failure
TEST_CONVERT=empty check failure
echo 'Super SARIF action checks passed.'
