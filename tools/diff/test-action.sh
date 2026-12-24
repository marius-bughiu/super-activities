#!/usr/bin/env bash
# Runs the script of the super-diff action with stand-ins for super and the GitHub CLI.
# Usage: test-action.sh [path of the real super tool, for one more check without a stand-in]
set -euo pipefail

tool=${1:-}
[[ -z $tool ]] || tool=$(cd -- "$(dirname -- "$tool")" && pwd -P)/$(basename -- "$tool")
samples=$(cd -- "$(dirname -- "$0")/../../samples/workflow-review" && pwd -P)
action=$(cd -- "$(dirname -- "$0")/../../.github/actions/super-diff" && pwd -P)
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
work=$(cd -P -- "$work" && pwd -P)
export GITHUB_WORKSPACE="$work/check out" GITHUB_OUTPUT="$work/output" GITHUB_STEP_SUMMARY="$work/summary" RUNNER_TEMP="$work/temp" TEST_WORK="$work"
export GITHUB_REPOSITORY=owner/repo GITHUB_EVENT_NAME=pull_request
export SUPER_BASE='main; $(touch bad)' SUPER_HEAD=feature SUPER_KEY=workflows SUPER_COMMENT=true SUPER_AUTHOR='github-actions[bot]' SUPER_PULL_REQUEST=7 SUPER_HEAD_REPOSITORY=owner/repo
mkdir -p "$work/bin" "$GITHUB_WORKSPACE" "$RUNNER_TEMP"

cat > "$work/bin/super" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
[[ $# == 10 && $1 == diff && $2 == "$SUPER_BASE" && $3 == "$SUPER_HEAD" && $4 == --commits && $5 == --repository && $6 == . ]] || exit 2
[[ $7 == --format && $8 == markdown && $9 == --output && ! -e ${10} ]] || exit 2
[[ ${TEST_CODE:-1} == 2 ]] || echo 'private-marker `report`' > "${10}"
[[ ${TEST_INCOMPLETE:-} != true ]] || printf '\n**Not compared**\n\n- `Bad.xaml` (second version): Invalid JSON.\n' >> "${10}"
exit "${TEST_CODE:-1}"
STUB
# Answers from comments.json with the jq that the real program has built in.
cat > "$work/bin/gh" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
echo "$*" >> "$TEST_WORK/calls"
[[ $1 == api ]] || exit 1
[[ ${TEST_DENIED:-} != true ]] || exit 1
case "$2 $3" in
    '--paginate repos/owner/repo/issues/7/comments?per_page=100') [[ $4 == --jq ]] || exit 1; jq -r "$5" "$TEST_WORK/comments.json" ;;
    '--method PATCH'|'--method POST') [[ ${TEST_READ_ONLY:-} != true && $5 == -F && $6 == body=@* && $7 == --silent ]] || exit 1; cp -- "${6#body=@}" "$TEST_WORK/body" ;;
    *) exit 1 ;;
esac
STUB
chmod +x "$work/bin/super" "$work/bin/gh"
export PATH="$work/bin:$PATH"

# Usage: check <success|failure> <call that changes a comment, or -> <yes|no: text in the summary>
check() {
    rm -f -- "$work/calls" "$work/body"
    : > "$GITHUB_OUTPUT"; : > "$GITHUB_STEP_SUMMARY"; : > "$work/calls"
    local result=success
    bash "$action/comment.sh" > "$work/log" 2>&1 || result=failure
    [[ $result == "$1" ]] || { cat "$work/log"; echo "Unexpected $result"; exit 1; }
    local change summary=no
    change=$(grep -Eo 'PATCH [^ ]+|POST [^ ]+' "$work/calls" || true)
    [[ ${change:--} == "$2" ]] || { echo "Unexpected call: $change"; exit 1; }
    [[ ! -s $GITHUB_STEP_SUMMARY ]] || summary=yes
    [[ $summary == "$3" ]] || { echo "Unexpected summary: $summary"; exit 1; }
    if grep -q 'private-marker' "$work/log"; then echo 'The log has the report'; exit 1; fi
    if [[ $2 != - && -f $work/body ]]; then
        [[ $(head -n 1 "$work/body") == '<!-- super-diff:workflows -->' && $(sed -n 2p "$work/body") == 'private-marker `report`' ]] || { echo 'Wrong comment'; exit 1; }
    fi
}

none='[]'
own='[{"id":1,"user":{"login":"somebody"},"body":"<!-- super-diff:workflows -->\nfake"},{"id":2,"user":{"login":"github-actions[bot]"},"body":"text <!-- super-diff:workflows -->"},
{"id":3,"user":{"login":"github-actions[bot]"},"body":"<!-- super-diff:other -->\n"},{"id":4,"user":{"login":"github-actions[bot]"},"body":"<!-- super-diff:workflows -->\r\nold"},{"id":5,"user":{"login":"github-actions[bot]"},"body":"<!-- super-diff:workflows -->\nolder"}]'
echo "$none" > "$work/comments.json"
check success 'POST repos/owner/repo/issues/7/comments' no
grep -Fxq 'changes=true' "$GITHUB_OUTPUT" && grep -q '^report=.*/report.md$' "$GITHUB_OUTPUT"
if grep -q '^::warning::' "$work/log"; then echo 'Unexpected warning'; exit 1; fi
# A file that could not be compared, alone and next to changes.
for code in 3 1; do
    TEST_INCOMPLETE=true TEST_CODE=$code check success 'POST repos/owner/repo/issues/7/comments' no
    grep -Fxq 'changes=true' "$GITHUB_OUTPUT"
    grep -q '^::warning::super diff could not compare every file' "$work/log"
done
# Without a change there is no new comment, but an old one must not stay wrong.
TEST_CODE=0 check success - no
grep -Fxq 'changes=false' "$GITHUB_OUTPUT"
echo "$own" > "$work/comments.json"
TEST_CODE=0 check success 'PATCH repos/owner/repo/issues/comments/4' no
check success 'PATCH repos/owner/repo/issues/comments/4' no

# Every way without a comment ends in the summary.
SUPER_HEAD_REPOSITORY=stranger/repo check success - yes
SUPER_HEAD_REPOSITORY='' check success - yes
SUPER_PULL_REQUEST='' check success - yes
SUPER_COMMENT=false check success - yes
[[ ! -s $work/calls ]] || exit 1
TEST_DENIED=true check success - yes
grep -q '^::warning::The comment could not be written' "$work/log"
TEST_READ_ONLY=true check success 'PATCH repos/owner/repo/issues/comments/4' yes

TEST_CODE=2 check failure - no
GITHUB_EVENT_NAME=pull_request_target check failure - no
SUPER_KEY='a" or true' check failure - no
SUPER_KEY='a-->b' check failure - no
SUPER_KEY='' check failure - no
SUPER_AUTHOR='x" or true or "' check failure - no
SUPER_COMMENT=yes check failure - no
SUPER_PULL_REQUEST='7/../8' check failure - no

# The defaults need the merge commit of a pull request.
export SUPER_BASE='HEAD^1' SUPER_HEAD=HEAD
commit() { git -C "$GITHUB_WORKSPACE" -c user.name=Test -c user.email=test@example.invalid -c commit.gpgsign=false -c core.hooksPath=/dev/null "$@" > /dev/null 2>&1; }
commit init --initial-branch=main
commit commit --allow-empty -m One
check failure - no
commit switch -c feature
commit commit --allow-empty -m Two
commit switch main
commit commit --allow-empty -m Three
commit merge --no-ff -m Merge feature
check success 'PATCH repos/owner/repo/issues/comments/4' no
[[ ! -e $GITHUB_WORKSPACE/bad ]] || exit 1

if [[ -n $tool ]]; then
    # A pull request with folders that have the names of both versions and the content of the other one.
    printf '#!/usr/bin/env bash\nexec %q "$@"\n' "$tool" > "$work/bin/super"
    mkdir "$GITHUB_WORKSPACE/Orders" "$GITHUB_WORKSPACE/HEAD" "$GITHUB_WORKSPACE/HEAD^1"
    cp -R "$samples/before/." "$GITHUB_WORKSPACE/Orders"
    commit add Orders
    commit commit -m Before
    commit switch -c shadow
    cp -R "$samples/after/." "$GITHUB_WORKSPACE/Orders"
    cp -R "$samples/before" "$GITHUB_WORKSPACE/HEAD/Orders"
    cp -R "$samples/after" "$GITHUB_WORKSPACE/HEAD^1/Orders"
    commit add .
    commit commit -m After
    commit switch main
    commit merge --no-ff -m Merge shadow
    SUPER_COMMENT=false check success - yes
    grep -Fxq 'changes=true' "$GITHUB_OUTPUT"
    grep -Fxq '#### `Orders/Main.xaml`' "$GITHUB_STEP_SUMMARY"
fi
echo 'Super diff action checks passed.'
