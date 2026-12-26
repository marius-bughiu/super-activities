#!/bin/sh
# Checks one project. The hook and both pipelines call this file, so that they run the same checks.
#   sh checks/check.sh <project folder> <new folder for the reports>
# SKIP_ANALYZER=1 leaves out the Workflow Analyzer. Only the hook sets it.
set -eu
project=$(cd "$1" && pwd -P)
mkdir "$2"
reports=$(cd "$2" && pwd -P)
failed=0

dotnet tool run super verify "$project" || failed=1
dotnet tool run super digest "$project" --max-size 4000 --output "$reports/digest.txt" || failed=1

if [ "${SKIP_ANALYZER:-}" != 1 ]; then
  code=0
  # The CLI must not replace the pinned version by itself.
  export UIPATH_CLI_DISABLE_VERSION_SYNC=1
  # --stop-on-rule-violation makes a finding on the Error level fail. Findings can hold business data, so the log
  # gets the rules only.
  uip rpa analyze "$project" --policy-file-type Studio --policy-file "$PWD/checks/RuleConfig.json" \
    --stop-on-rule-violation --log-level info --output json > "$reports/analyzer.json" 2> /dev/null || code=$?
  if ! dotnet tool run super sarif "$project" --input "$reports/analyzer.json" --output "$reports/analyzer.sarif"; then
    echo "The Workflow Analyzer did not finish. It ended with exit code $code." >&2
    failed=1
  elif [ "$code" -ne 0 ] || grep -q '"level": *"error"' "$reports/analyzer.sarif"; then
    # The second test also fails if a later version of the CLI ends with 0.
    echo 'The Workflow Analyzer found errors:' >&2
    grep -A 2 '"ruleId"' "$reports/analyzer.sarif" | grep -B 2 '"level": *"error"' |
      sed -n 's/.*"ruleId": *"\([A-Za-z0-9-]*\)".*/  \1/p' | sort | uniq -c >&2 || true
    failed=1
  fi
fi
exit "$failed"
