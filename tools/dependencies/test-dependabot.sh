#!/usr/bin/env bash
set -euo pipefail

# Read the real YAML with yq v4, also used by the release tests.
nuget="$(yq -o=json '.updates[] | select(.package-ecosystem == "nuget")' .github/dependabot.yml)"
jq -se '
  length == 1 and (.[0] |
    .directory == "/" and .schedule.interval == "weekly" and
    ([.groups[] | select(.patterns == ["*"]) | ."applies-to"] | sort)
      == ["security-updates", "version-updates"] and
    ([.ignore[] | select(keys == ["dependency-name"]) | ."dependency-name"] | sort)
      == ["System.Activities.Metadata", "System.Activities.ViewModels", "UiPath.Activities.Api", "UiPath.Workflow*"]
  )
' <<< "$nuget"
