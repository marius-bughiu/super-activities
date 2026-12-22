"""Check the ENG-10 package map against the same MSBuild properties used by pack."""

import json
from pathlib import Path
import re
import subprocess
import unittest


ROOT = Path(__file__).resolve().parents[2]
EXCEPTIONS = {"M.Super.Extensions", "M.Super.Extensions.Abstractions", "M.Super.Cli", "M.Super.Templates"}
ACTIVITY = re.compile(r"M\.Super\.(?:[A-Z][A-Za-z0-9]*\.){0,2}Activities")


def check_ids(packages):
    seen = set()
    for package in packages:
        if len(package) > 100 or (package not in EXCEPTIONS and not ACTIVITY.fullmatch(package)):
            raise ValueError(f"Unexpected package ID {package!r}. Follow docs/package-identity.md.")
        if package.casefold() in seen:
            raise ValueError(f"Duplicate package ID {package!r}")
        seen.add(package.casefold())


def package_rows():
    roadmap = (ROOT / "ROADMAP.md").read_text(encoding="utf-8")
    _, section = roadmap.split("<!-- GEN:PACKAGES -->")
    table, _ = section.split("<!-- /GEN:PACKAGES -->")
    header, separator, *rows = table.strip().splitlines()
    if not header.startswith("| Package | Status |") or not separator.startswith("| --- |") or not rows:
        raise ValueError("Missing package map in ROADMAP.md")
    for row in rows:
        match = re.match(r"^\| `([^`]+)` \| (Existing|Proposed) \|", row)
        if not match:
            raise ValueError(f"Malformed package row in ROADMAP.md: {row}")
        yield match.groups()


class PackageIdentityTests(unittest.TestCase):
    def test_map_and_packable_projects(self):
        rows = list(package_rows())
        check_ids(package for package, _ in rows)
        listed = dict(rows)
        projects = []
        for path in sorted((ROOT / "src").glob("*/*.csproj")):
            result = subprocess.check_output([
                "dotnet", "msbuild", str(path), "-nologo",
                "-getProperty:PackageId,AssemblyName,MinVerTagPrefix,IsPackable",
            ], cwd=ROOT)
            props = json.loads(result)["Properties"]
            if props["IsPackable"].lower() == "false":
                continue
            package = props["PackageId"]
            projects.append(package)
            with self.subTest(project=path.name):
                self.assertIn(package, listed)
                self.assertEqual(package + "-v", props["MinVerTagPrefix"])
                assembly = package.removeprefix("M.")
                self.assertEqual(assembly, props["AssemblyName"])
                self.assertEqual(ROOT / "src" / assembly / f"{assembly}.csproj", path)
        check_ids(projects)
        self.assertTrue(projects)
        for package, status in rows:
            if status == "Existing":
                self.assertIn(package, projects)

    def test_provider_and_registry_limits(self):
        check_ids(["M.Super.Messaging.Kafka.Activities", "M.Super.Data.SqlServer.Activities"])
        for bad in ["Other.Super.Json.Activities", "M.Super.Json", "M.Super..Activities",
                    "M.Super." + "X" * 90 + ".Activities"]:
            with self.subTest(package=bad), self.assertRaises(ValueError):
                check_ids([bad])
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            check_ids(["M.Super.OData.Activities", "M.Super.Odata.Activities"])


if __name__ == "__main__":
    unittest.main()
