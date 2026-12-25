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
    (.groups | keys_unsorted | index("benchmark") < index("nuget")) and
    .groups.benchmark == {
      "applies-to": "version-updates", "patterns": ["BenchmarkDotNet", "Microsoft.CodeAnalysis.CSharp"]
    } and
    .groups.nuget."exclude-patterns" == .groups.benchmark.patterns and
    (.groups."nuget-security" | has("exclude-patterns") | not) and
    ([.groups[] | select(.patterns == ["*"]) | ."applies-to"] | sort)
      == ["security-updates", "version-updates"] and
    ([.ignore[] | select(keys == ["dependency-name"]) | ."dependency-name"] | sort)
      == ["System.Activities.Metadata", "System.Activities.ViewModels", "UiPath.Activities.Api",
        "UiPath.CodedWorkflows", "UiPath.Workflow*"] and
    # Raised by hand. An entry without update-types would hide their security updates as well.
    ([.ignore[] | select(has("update-types")) | {(."dependency-name"): (."update-types" | sort)}] | add) == ({
      "Azure.Core": ["major", "minor"], "Azure.Messaging.ServiceBus": ["major", "minor", "patch"],
      "Microsoft.Data.SqlClient": ["major", "minor", "patch"], "Npgsql": ["major", "minor", "patch"],
      "RabbitMQ.Client": ["major", "minor"], "StackExchange.Redis": ["major", "minor", "patch"]
    } | map_values(map("version-update:semver-" + .))) and
    (.ignore | length) == 11
  ))
' <<< "$config"
