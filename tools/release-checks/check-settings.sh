#!/usr/bin/env bash
# Read the live release settings with a maintainer's gh login. Never used in untrusted PR jobs.
set -euo pipefail

repo=$(gh repo view --json nameWithOwner -q .nameWithOwner)
owner=${repo%/*}
api="repos/$repo"
environment="$api/environments/nuget-publish"
tags='M.Super.*-v*'

echo "Checking Actions SHA pinning and the NuGet profile setting on $repo"
gh api "$api/actions/permissions" | jq -e '.enabled and .sha_pinning_required' >/dev/null
gh api "$api/actions/secrets/NUGET_USER" | jq -e '.name == "NUGET_USER"' >/dev/null

echo "Checking the required owner review and tag-only deployment policy"
gh api "$environment" | jq -e --arg owner "$owner" '
  .deployment_branch_policy.custom_branch_policies and
  any(.protection_rules[];
    .type == "required_reviewers" and .prevent_self_review == false and
    [.reviewers[].reviewer.login] == [$owner])
' >/dev/null
gh api "$environment/deployment-branch-policies" | jq -e --arg tags "$tags" '
  .total_count == 1 and .branch_policies[0].type == "tag" and .branch_policies[0].name == $tags
' >/dev/null

echo "Checking release tag restrictions"
id=$(gh api --paginate "$api/rulesets" | jq -rs '
  [ .[][] | select(.name == "Restrict Super release tags to repository admins") ]
  | if length == 1 then .[0].id else error("Expected one release tag ruleset") end')
gh api "$api/rulesets/$id" | jq -e --arg ref "refs/tags/$tags" '
  .target == "tag" and .enforcement == "active" and
  .conditions.ref_name.include == [$ref] and .conditions.ref_name.exclude == [] and
  ([.rules[].type] | contains(["creation", "update", "deletion"])) and
  (.bypass_actors | length) == 1 and
  (.bypass_actors[0] | .actor_type == "RepositoryRole" and .actor_id == 5 and .bypass_mode == "always")
' >/dev/null
echo "Release settings match the repository policy."
