"""Check the contributor guide and issue forms from the repo root with Mike Farah's yq v4."""

import json
from pathlib import Path
import re
import subprocess
import unittest
import xml.etree.ElementTree as ET


REPORT = "https://github.com/marius-bughiu/super-activities/security/advisories/new"
FORMS = Path(".github/ISSUE_TEMPLATE")


def read_yaml(path):
    return json.loads(subprocess.check_output(["yq", "-o=json", ".", str(path)]))


class GuidanceTests(unittest.TestCase):
    def test_offline_sample_choices_link_to_matching_setup_instructions(self):
        samples = Path("samples/README.md")
        heading = "Choose an offline sample"
        anchor = heading.lower().replace(" ", "-")
        for page, prefix in (("README.md", ""), ("docs/getting-started.md", "../")):
            intro = Path(page).read_text(encoding="utf-8").partition("\n## ")[0]
            self.assertIn(f"]({prefix}samples/README.md#{anchor})", intro)

        guide = samples.read_text(encoding="utf-8").partition(f"## {heading}\n")[2].partition("\n## ")[0]
        rows = [line for line in guide.splitlines() if line.startswith("| ") and ("](" in line or "M.Super." in line)]
        self.assertGreaterEqual(len(rows), 5)
        package = re.compile(r"`M\.Super\.[\w.]+`")
        for row in rows:
            with self.subTest(row=row):
                link = re.search(r"\]\(([\w-]+/README\.md)\)", row)
                self.assertIsNotNone(link)
                instructions = (samples.parent / link[1]).read_text(encoding="utf-8")
                setup = instructions.partition("\n1. ")[2].partition("\n2. ")[0]
                self.assertEqual(package.findall(row), package.findall(setup))

    def test_local_sample_setup_matches_the_pack_script(self):
        setup = Path("samples/README.md").read_text(encoding="utf-8")
        contributing = Path("CONTRIBUTING.md").read_text(encoding="utf-8")
        restore = next(line for line in contributing.splitlines() if line.startswith("dotnet restore "))
        commands = setup.split("```powershell\n")[1].split("```")[0].strip().splitlines()
        self.assertEqual([restore, r".\pack.ps1"], [line.strip() for line in commands])
        script = Path("pack.ps1").read_text(encoding="utf-8")
        version = re.search(r'\$version\s*= "([^"]+)\$revision"', script)[1]
        folder = re.search(r"dotnet pack .* -o (\S+)", script)[1]
        for item in (version, folder, "Include Prerelease", "Official", "Visual Basic", "**Windows**",
                     "1.0.1", "Write Message", "M.Super.Calendar.Activities", "unreleased", "UiPath.System.Activities"):
            self.assertIn(item, setup)
        self.assertIn("](../README.md#building-from-source)", setup)
        self.assertIn("](../docs/package-docs.md#verify-studio-desktop-restore)", setup)

    def test_standalone_samples_link_to_setup_and_name_their_packages(self):
        packages = json.loads(Path(".github/release.json").read_text(encoding="utf-8"))["packages"]
        standalone = {name for name, deps in packages.items() if not deps and name.endswith(".Activities")}
        for workflow in sorted(Path("samples").glob("*/*.xaml")):
            xaml = workflow.read_text(encoding="utf-8")
            used = {"M." + name for name in re.findall(r'assembly=(Super[.\w]*\.Activities)"', xaml)}
            # A package used through another (e.g. Messaging through Kafka) needs no separate install.
            direct = used.difference(*(packages[name] for name in used))
            if not direct & standalone:
                continue
            with self.subTest(workflow=workflow):
                guide = workflow.with_name("README.md").read_text(encoding="utf-8")
                setup = guide.partition("\n1. ")[2].partition("\n2. ")[0]
                self.assertIn("](../README.md)", setup)
                for package in direct:
                    self.assertIn(f"`{package}`", setup)
                for package in ("UiPath.System.Activities", "UiPath.Testing.Activities"):
                    if f'assembly={package}"' in xaml:
                        self.assertIn(f"`{package}`", setup)
                if 'assembly=UiPath.Web.Activities"' in xaml:
                    self.assertIn("`UiPath.WebAPI.Activities` 2.5.3", setup)

    def test_file_poll_can_finish_after_the_budget(self):
        sample = Path("samples/poll-file")
        poll = ET.parse(sample / "WaitForFile.xaml").find(".//{*}PollUntil")
        self.assertEqual(poll.get("Strategy"), "Fixed")
        self.assertEqual(poll.get("Timeout"), "00:05:00")
        self.assertEqual(poll.get("InitialDelay"), "00:00:02")
        guide = " ".join((sample / "README.md").read_text(encoding="utf-8").split())
        self.assertNotIn("at the latest", guide)
        self.assertIn("PollUntil.md#timeout)", guide)
        self.assertIn("System.TimeoutException", guide)
        self.assertIn("starts no new check at or after five minutes", guide)
        self.assertRegex(guide, r"04:58.*05:01.*still succeeds")

    def test_nuget_101_studio_items_link_to_their_upgrade_steps(self):
        readme = Path("README.md").read_text(encoding="utf-8")
        table = readme.partition("### NuGet 1.0.1\n")[2].partition("\n### ")[0]
        for package, item, path, heading in (
            ("M.Super.AppInsights.Activities", "App Insights", "app-insights-transactions", "Move from the events of version 1"),
            ("M.Super.Extensions", "Super Initialize", "package-identity", "Upgrading existing projects"),
            ("M.Super.Activities", "Write Message", "activities-charter", "Migrating from 1.0.1"),
        ):
            with self.subTest(package=package):
                link = f"[{package}](https://www.nuget.org/packages/{package}/1.0.1)"
                row = next((line for line in table.splitlines() if link in line), "")
                self.assertIn(f"**{item}**", row)
                anchor = heading.lower().replace(" ", "-").replace(".", "")
                self.assertIn(f"](docs/{path}.md#{anchor})", row)
                guide = Path(f"docs/{path}.md").read_text(encoding="utf-8")
                self.assertIn(f"## {heading}", guide.splitlines())

    def test_published_getting_started_query_counts_only_the_sample_activity(self):
        readme = Path("README.md").read_text(encoding="utf-8")
        self.assertIn("](docs/getting-started.md)", readme.partition("## Packages")[0])
        guide = Path("docs/getting-started.md").read_text(encoding="utf-8")
        for package in ("M.Super.AppInsights.Activities", "M.Super.Extensions"):
            self.assertIn(f"](https://www.nuget.org/packages/{package}/1.0.1)", guide)
        # Version 1.0.1 uses this field and event shape. The source quick start uses requests.
        self.assertIn("Instrumentation Key", guide)
        self.assertIn("App Insights extension is DORMANT", guide)
        queries = re.findall(r"^```kusto\n(.+?)\n```$", guide, re.MULTILINE | re.DOTALL)
        self.assertEqual(len(queries), 1)
        self.assertNotIn(";", queries[0])
        lines = queries[0].strip().splitlines()
        self.assertEqual(lines[0], "customEvents")
        self.assertIn('| where name == "Activity"', lines)
        self.assertIn('| where tostring(customDimensions.ActivityName) == "SuperSmoke"', lines)
        self.assertIn('| where tostring(customDimensions.State) == "Closed"', lines)
        self.assertEqual(lines[-1], "| summarize MatchingRows = count()")

    def test_diagnostic_codes_have_one_documented_cause_and_action(self):
        codes = set()
        for path in Path("src").rglob("*.cs"):
            # Skip the output of a build.
            if {"bin", "obj"} & set(path.parts):
                continue
            codes.update(re.findall(r"\bSUPER-D[0-9]{3}\b", path.read_text(encoding="utf-8")))
        guide = Path("docs/diagnostics.md").read_text(encoding="utf-8")
        documented = re.findall(r"^\| `(SUPER-D[0-9]{3})` \| [^|\n]+ \| [^|\n]+ \|$", guide, re.MULTILINE)
        self.assertCountEqual(documented, codes)
        self.assertTrue({f"SUPER-D{i:03}" for i in range(1, 22)} <= codes)

    def test_build_instructions_match_clean_checkout_jobs(self):
        guide = Path("CONTRIBUTING.md").read_text(encoding="utf-8")
        block = re.search(r"^```sh\n(.+?)\n```$", guide, re.MULTILINE | re.DOTALL)
        self.assertIsNotNone(block)
        steps = read_yaml(".github/workflows/community.yml")["jobs"]["contributor"]["steps"]
        commands = [s["run"] for s in steps if s.get("id") in ("restore", "build", "test")]
        self.assertEqual(commands, block[1].splitlines())

    def test_private_reporting_link(self):
        config = read_yaml(FORMS / "config.yml")
        self.assertFalse(config["blank_issues_enabled"])
        self.assertIn(REPORT, [link["url"] for link in config["contact_links"]])
        self.assertIn(REPORT, Path("SECURITY.md").read_text(encoding="utf-8"))

    def test_remediation_queries_only_report_counts(self):
        guide = Path("docs/telemetry-remediation.md").read_text(encoding="utf-8")
        queries = re.findall(r"^```kusto\n(.+?)\n```$", guide, re.MULTILINE | re.DOTALL)
        self.assertEqual(len(queries), 2)
        for query, (table, properties) in zip(queries, (("customEvents", "customDimensions"), ("AppEvents", "Properties"))):
            with self.subTest(table=table):
                lines = query.strip().splitlines()
                self.assertEqual(lines[0], table)
                self.assertNotIn(";", query, "keep a single result set")
                self.assertIn(f"bag_keys({properties})", query)
                self.assertIn('startswith_cs "Arg."', query)
                self.assertIn("| take 1)", query, "count each event only once")
                self.assertEqual(lines[-1], "| summarize MatchingRows = count()")
                if table == "AppEvents":
                    self.assertIn('_ResourceId =~ "<component-resource-id>"', query)

    def test_public_forms(self):
        expected = {
            "bug": ("type/bug", {"package", "studio", "robot", "project", "framework", "steps", "result"}),
            "activity": ("type/feature", {"versions", "target", "name", "need", "example"}),
            "feature": ("type/feature", {"versions", "target", "package", "problem", "outcome"}),
        }
        for name, (label, required) in expected.items():
            with self.subTest(form=name):
                form = read_yaml(FORMS / f"{name}.yml")
                self.assertIn(label, form["labels"])
                self.assertIn(REPORT, form["body"][0]["attributes"]["value"])
                inputs = [f for f in form["body"] if f["type"] != "markdown"]
                fields = {f["id"]: f for f in inputs}
                self.assertEqual(len(fields), len(inputs), "duplicate field ID")
                self.assertEqual(len({f["attributes"]["label"] for f in inputs}), len(inputs))
                for key in required:
                    self.assertIs(fields[key]["validations"]["required"], True, key)
                self.assertIs(fields["privacy"]["attributes"]["options"][0]["required"], True)


if __name__ == "__main__":
    unittest.main()
