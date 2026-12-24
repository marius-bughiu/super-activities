#!/usr/bin/env bash
set -euo pipefail

fail() { printf '%s\n' "$1" >&2; exit 1; }

# With this event the token can write although the content comes from a fork.
[[ ${GITHUB_EVENT_NAME:-} != pull_request_target ]] || fail 'Use the pull_request event.'
[[ ${SUPER_KEY:-} =~ ^[a-zA-Z0-9._/-]{1,64}$ && $SUPER_KEY != *--* ]] || fail 'Use a short key of letters, digits and single ._/- characters.'
[[ ${SUPER_AUTHOR:-} =~ ^[a-zA-Z0-9_-]{1,100}(\[bot\])?$ ]] || fail 'Provide the login that owns the token.'
[[ ${SUPER_COMMENT-true} == true || ${SUPER_COMMENT-true} == false ]] || fail 'Set comment to true or false.'
[[ ${SUPER_PULL_REQUEST:-} =~ ^[0-9]{0,18}$ ]] || fail 'The pull request has no number.'

cd -- "$GITHUB_WORKSPACE"
if [[ $SUPER_BASE == 'HEAD^1' && $SUPER_HEAD == HEAD ]] && ! git rev-parse --verify --quiet 'HEAD^2^{commit}' > /dev/null; then
    fail 'Check out the merge commit of the pull request with fetch-depth: 2, or set base and head.'
fi
work=$(mktemp -d "$RUNNER_TEMP/super-diff.XXXXXXXX")
report="$work/report.md"
code=0
# The pull request chooses its file names. --commits keeps a folder named HEAD from replacing the commit.
super diff "$SUPER_BASE" "$SUPER_HEAD" --commits --repository . --format markdown --output "$report" || code=$?
[[ $code == 0 || $code == 1 || $code == 3 ]] || fail 'super diff failed.'
[[ -s $report ]] || fail 'super diff wrote no report.'
# Text of a workflow is always inside a code span and never fills a line, so nobody can fake or hide this heading.
if grep -Fxq '**Not compared**' "$report"; then echo '::warning::super diff could not compare every file. The report names them.'; fi
changes=true
[[ $code != 0 ]] || changes=false
printf 'changes=%s\nreport=%s\n' "$changes" "$report" >> "$GITHUB_OUTPUT"

# GitHub does not show an HTML comment. The marker finds the comment of the last run again.
marker="<!-- super-diff:$SUPER_KEY -->"
{ printf '%s\n' "$marker"; cat -- "$report"; } > "$work/comment.md"

post() {
    local path="repos/$GITHUB_REPOSITORY/issues" id
    # Anybody can write the marker into a comment, so the author counts too.
    id=$(gh api --paginate "$path/$SUPER_PULL_REQUEST/comments?per_page=100" \
        --jq ".[] | select(.user.login == \"$SUPER_AUTHOR\" and (.body | startswith(\"$marker\"))) | .id") || return 1
    id=${id%%$'\n'*}
    if [[ $id =~ ^[0-9]+$ ]]; then
        gh api --method PATCH "$path/comments/$id" -F "body=@$work/comment.md" --silent
    elif [[ $code != 0 ]]; then
        gh api --method POST "$path/$SUPER_PULL_REQUEST/comments" -F "body=@$work/comment.md" --silent
    fi
}

if [[ ${SUPER_COMMENT-true} == true && -n $SUPER_PULL_REQUEST ]]; then
    # GitHub gives a pull request from a fork a token that cannot write.
    if [[ ${SUPER_HEAD_REPOSITORY:-} == "$GITHUB_REPOSITORY" ]]; then
        if post; then exit; fi
        echo '::warning::The comment could not be written. Check the pull-requests: write permission. The report is in the job summary.'
    else
        echo 'The report is in the job summary, because a pull request from a fork gets no comment.'
    fi
fi
cat -- "$report" >> "$GITHUB_STEP_SUMMARY"
