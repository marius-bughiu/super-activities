"""Merge the activity test suites' Cobertura line hits and enforce the PR coverage floor.

With --suites, print the names of these suites instead.
"""

import json
import os
from pathlib import Path
import subprocess
import sys
import xml.etree.ElementTree as ET


FLOOR = "tests/coverage-floor.txt"
RELEASE = Path(__file__).resolve().parents[2] / ".github/release.json"
# The suites of its consumers cover Abstractions. The CLI needs .NET 10 and has a CI step of its own.
WITHOUT_SUITE = {"M.Super.Extensions.Abstractions", "M.Super.Cli"}


def suites(packages=None):
    packages = packages or json.loads(RELEASE.read_text(encoding="utf-8"))["packages"]
    return [f"{package.removeprefix('M.')}.Tests" for package in packages if package not in WITHOUT_SUITE]


def line_counts(reports):
    # Suites exercise shared libraries. A hit in any suite covers that source line.
    lines = {}
    for report in reports:
        document = ET.parse(report)
        # Coverlet chooses a common source root for each report. A suite that loads
        # only Extensions reports "File.cs", another "Super.Extensions/File.cs".
        roots = document.findall("./sources/source")
        if len(roots) > 1:
            raise ValueError("Expected a single Coverlet source root per report")
        root = Path((document.findtext("./sources/source") or "").replace("\\", "/"))
        for package in document.findall("./packages/package"):
            for cls in package.findall("./classes/class"):
                filename = root / cls.attrib["filename"].replace("\\", "/")
                for line in cls.findall("./lines/line"):
                    key = (package.attrib["name"], filename, line.attrib["number"])
                    lines[key] = lines.get(key, False) or int(line.attrib["hits"]) > 0
    if not lines:
        raise ValueError("No activity source lines found in the coverage reports")
    return sum(lines.values()), len(lines)


def check(covered, total, floor, previous):
    if not 0 < floor <= 100 or floor < previous:
        raise ValueError(f"Coverage floor must be 1–100 and cannot fall below {previous}%")
    if covered * 100 < floor * total:
        raise ValueError(f"Activity line coverage is below {floor}%")


def main(directory):
    reports = []
    for suite in suites():
        files = list((directory / suite).glob("*/coverage.cobertura.xml"))
        if len(files) != 1:
            raise ValueError(f"Expected one fresh coverage report for {suite}, found {len(files)}")
        reports.extend(files)
    covered, total = line_counts(reports)
    floor = int(Path(FLOOR).read_text())
    previous = 0
    base = os.environ.get("BASE_SHA")
    if base and subprocess.check_output(["git", "ls-tree", base, "--", FLOOR]):
        previous = int(subprocess.check_output(["git", "show", f"{base}:{FLOOR}"]))

    summary = f"Activity line coverage **{covered / total:.2%}** ({covered}/{total} lines, floor {floor}%)"
    print(summary)
    if "GITHUB_STEP_SUMMARY" in os.environ:
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as output:
            print(summary, file=output)
    check(covered, total, floor, previous)


if __name__ == "__main__":
    if sys.argv[1:] == ["--suites"]:
        # Without a line end, which Git Bash on Windows would add to the last name.
        print(*suites(), end="")
    else:
        main(Path(sys.argv[1]))
