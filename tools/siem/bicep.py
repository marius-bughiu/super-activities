"""Compile and lint the Azure template for Microsoft Sentinel. Needs the Bicep CLI, which GitHub's Ubuntu image contains."""
import json
import re
import subprocess
import sys
from pathlib import Path

FOLDER = Path(__file__).resolve().parents[2] / "src/Super.Siem.Activities/tools/sentinel"
RESOURCES = {
    "Microsoft.OperationalInsights/workspaces", "Microsoft.SecurityInsights/onboardingStates",
    "Microsoft.OperationalInsights/workspaces/tables", "Microsoft.Insights/dataCollectionEndpoints",
    "Microsoft.Insights/dataCollectionRules", "Microsoft.Authorization/roleAssignments",
    "Microsoft.OperationalInsights/workspaces/savedSearches"}


def findings(text):
    """The warnings and errors in the output of Bicep. A wrong property name is only a warning there."""
    return [line for line in text.splitlines() if re.search(r"\) : (Warning|Error) ", line)]


def check(template, folder):
    """Compare the compiled template with the files that it loads."""
    resources = template["resources"]
    items = resources.values() if isinstance(resources, dict) else resources
    types = {item["type"] for item in items if not item.get("existing")}
    if types != RESOURCES:
        raise ValueError(f"The template creates other resources: {sorted(types ^ RESOURCES)}")
    loaded = list(template["variables"].values())
    if json.loads((folder / "columns.json").read_text(encoding="utf-8")) not in loaded:
        raise ValueError("The template has other columns than columns.json.")
    text = json.dumps(template)
    for query in folder.glob("parsers/*.kql"):
        if json.dumps(query.read_text(encoding="utf-8")) not in text:
            raise ValueError(f"The template does not deploy {query.name}.")


def compiled(file):
    """The ARM template of a Bicep file. Exits with the findings if there is a warning or an error."""
    subprocess.run(["bicep", "--version"], check=True)
    build = subprocess.run(["bicep", "build", "--stdout", file], capture_output=True, text=True)
    lint = subprocess.run(["bicep", "lint", file], capture_output=True, text=True)
    problems = findings(build.stderr) + findings(lint.stderr + lint.stdout)
    if build.returncode or lint.returncode or problems:
        sys.exit("\n".join(problems) or build.stderr + lint.stderr)
    return json.loads(build.stdout)


def main():
    check(compiled(str(FOLDER / "main.bicep")), FOLDER)
    print("The Azure template compiles without a warning.")


if __name__ == "__main__":
    main()
