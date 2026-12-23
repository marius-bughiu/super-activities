#!/usr/bin/env bash
# Count what the governance rules report on public UiPath projects.
#
#   bash tools/rule-samples/measure.sh <new folder>
#
# summary.md in that folder holds the table for docs/security-rules.md. findings.tsv lists every
# finding for review. The projects are untrusted data. Git reads no user configuration here, runs
# no hook, writes no link and checks out only the files that the rules read.
set -euo pipefail

mkdir "$1"
folder="$(cd "$1" && pwd)"
cd "$(dirname "$0")/../.."
export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1 GIT_TERMINAL_PROMPT=0

while read -r repository commit; do
  target="$folder/${repository/\//__}"
  git init -q "$target"
  git -C "$target" config core.symlinks false
  git -C "$target" config core.hooksPath /dev/null
  git -C "$target" remote add origin "https://github.com/$repository.git"
  git -C "$target" fetch -q --depth 1 --filter=blob:none origin "$commit"
  git -C "$target" sparse-checkout set --no-cone '*.xaml' '*.json' '*.config' '*.settings' '*.xml' '*.yaml' '*.yml' \
    '*.ini' '*.env' '.env.*' '*.properties' '*.toml' '*.pem' '*.key' '*onfig*.xls[xm]' '*ettings*.xls[xm]'
  git -C "$target" checkout -q --detach "$commit"
done <<'SAMPLES'
UiPath-Services/Attended_Framework 80453de0ef09a494a69a9ccca05f5b596b179c27
UiPath-Services/OrchestratorManager 873b0ab5eaa031d3b11b7118fb830e8c5853cbc5
UiPath-Services/Prebuilts_AddBookmarksToPdf 97bfa143df3468bc0eaca6aa87dc5601dfa328e7
UiPath-Services/ReusableComponents-Samples 7463d07c32f53e188778cf8d2827f698b9cb2872
UiPath-Services/StudioTemplates 1fb525b50478a3bd08f409de3648fdb579249cb5
UiPath/Community.Activities 7f32245800efbae4823c0125ad3133447b430fcc
UiPath/IT-Automation-Workflow-Solutions e4c63081ab60978616e6fd17e3b10aa0bff4a111
UiPath/ReFrameWork 9778e76f06899eb9b5def1570fadd0fe6b8bddf2
UiPath/Workflow-Inspector e73a500fd7696e0af60aff94a73af984a24c149e
UiPath/codedautomations-samples de22fc4ecad1e3cd545237087dbebf76075b0252
UiPath/skills 8118575f3fa99c9c3a8159635244305733ad28c5
SAMPLES

SUPER_RULE_SAMPLES="$folder" dotnet test tests/Super.Governance.Activities.Tests -f net10.0 -c Release \
  --filter FullyQualifiedName~SampleProjectTests
cat "$folder/summary.md"
