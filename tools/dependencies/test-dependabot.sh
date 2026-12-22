#!/usr/bin/env bash
set -euo pipefail

# Read the real YAML with yq v4, also used by the release tests.
config="$(yq -o=json '.' .github/dependabot.yml)"
jq -e '
  .registries."uipath-official" == {
    "type": "nuget-feed", "url": "https://pkgs.uipath.com/official/index.json"
  } and
  ([.updates[] | select(."package-ecosystem" == "nuget")] |
  length == 1 and (.[0] |
    .registries == ["uipath-official"] and
    .directory == "/" and .schedule.interval == "weekly" and
    ([.groups[] | select(.patterns == ["*"]) | ."applies-to"] | sort)
      == ["security-updates", "version-updates"] and
    ([.ignore[] | select(keys == ["dependency-name"]) | ."dependency-name"] | sort)
      == ["System.Activities.Metadata", "System.Activities.ViewModels", "UiPath.Activities.Api", "UiPath.Workflow*"]
  ))
' <<< "$config"
