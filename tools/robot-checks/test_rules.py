import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET

import check
import inject
import rules

SAMPLE = {rule["Id"]: rule for rule in json.loads(inject.POLICY.read_text(encoding="utf-8"))["Rules"]}


class RuleTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()

    def test_projects_cover_every_security_rule_in_both_languages(self):
        for platform in ("Portable", "Windows"):
            names = {}
            for language in inject.LANGUAGES:
                with self.subTest(platform=platform, language=language):
                    folder = rules.project(self.root, platform, language, "2.0.0")
                    manifest = json.loads((folder / "project.json").read_bytes())
                    self.assertEqual((manifest["targetFramework"], manifest["expressionLanguage"]), (platform, language))
                    self.assertEqual(manifest["dependencies"], {check.GOVERNANCE: "[2.0.0]", **{
                        name: f"[{version}]" for name, version in rules.PACKAGES.items()}})
                    self.assertEqual((folder / "Desktop.xaml").exists(), platform == "Windows")
                    for path in (*folder.glob("*.xaml"), folder / rules.SETTINGS):
                        self.assertNotIn("@@", path.read_text(encoding="utf-8"))
                    levels = {code: rule["ErrorLevel"] for code, rule in SAMPLE.items() if code.startswith("SUPER-SEC-")}
                    findings = rules.expected(folder, levels)
                    # The Private option exists only in Windows projects.
                    self.assertEqual({code for _, code, *_ in findings},
                                     set(levels) - ({"SUPER-SEC-007"} if platform == "Portable" else set()))
                    # The other AI rules need packages that this project does not have.
                    self.assertEqual({name.split(" ")[0] for _, name, _ in rules.activities(folder) if name.startswith("SUPER-AI-")},
                                     {"SUPER-AI-003", "SUPER-AI-006", "SUPER-AI-007"})
                    names[language] = sorted(rules.activities(folder))
                    # Findings are told apart by name, and located by designer ID.
                    self.assertEqual(len({name for _, name, _ in names[language]}), len(names[language]))
                    self.assertTrue(all(designer for *_, designer in names[language]))
            self.assertEqual(*names.values())

    def test_fixtures_and_sources_keep_credentials_out_of_the_repository(self):
        for path in (*rules.FIXTURES.rglob("*.*"), Path(rules.__file__), Path(__file__)):
            for secret in rules.SECRETS.values():
                self.assertNotIn(secret, path.read_text(encoding="utf-8"))
        self.assertEqual(len(rules.SECRETS["github"]), 40)

    def test_adds_the_public_feeds_to_the_local_packages(self):
        config = ET.parse(rules.sources(self.root, self.root / "feed"))
        packages, = config.getroot()
        self.assertEqual(packages[0].tag, "clear")
        values = {source.get("key"): source.get("value") for source in packages.findall("add")}
        self.assertEqual(values["Super"], str(self.root / "feed"))
        self.assertEqual(values["UiPath-Official"], "https://pkgs.uipath.com/official/index.json")
        self.assertEqual(values["nuget.org"], "https://api.nuget.org/v3/index.json")

    def test_policies_differ_from_the_sample_only_where_the_check_needs_it(self):
        path = self.root / "policy.json"
        levels = rules.write_policy(path)
        for rule in json.loads(path.read_bytes())["Rules"]:
            if rule["Id"] == "ST-USG-027":
                self.assertEqual(rule["Parameters"], [{"Name": "RequiredPackages", "Value": check.GOVERNANCE}])
            else:
                self.assertEqual(rule, {**SAMPLE[rule["Id"]], "IsEnabled": rule["Id"].startswith(rules.RULES)})
        self.assertEqual((levels["SUPER-SEC-003"], levels["SUPER-SEC-005"]), ("Warning", "Information"))

        levels = rules.write_policy(path, rules.ENFORCED)
        for rule in json.loads(path.read_bytes())["Rules"]:
            if not rule["Id"].startswith(rules.RULES):
                self.assertEqual(rule["ErrorLevel"], SAMPLE[rule["Id"]]["ErrorLevel"])
                continue
            self.assertEqual((rule["ErrorLevel"], levels[rule["Id"]]), ("Error", "Error"))
            values = {parameter["Name"]: parameter["Value"] for parameter in rule["Parameters"]}
            self.assertEqual(list(values), [parameter["Name"] for parameter in SAMPLE[rule["Id"]]["Parameters"]])
            self.assertEqual({name: value for name, value in values.items() if value is not None},
                             rules.ENFORCED.get(rule["Id"], {"Suppressions": "*"}))

    def run_analysis(self, change=lambda case, findings: findings):
        """Answer like the CLI, with paths from the platform and the descriptions of the real rules."""
        folder = rules.project(self.root, "Windows", "CSharp", "2.0.0-ci.1")

        def run(args, **kwargs):
            self.assertEqual(args[:4], ["uip", "rpa", "analyze", str(folder)])
            policy = json.loads(Path(args[args.index("--policy-file") + 1]).read_bytes())
            levels = {rule["Id"]: rule["ErrorLevel"].replace("Info", "Information") for rule in policy["Rules"]}
            blocked = levels["SUPER-SEC-001"] == "Error"
            findings = []
            for level, code, path, subject, designer in rules.expected(folder, levels) + (rules.packages(folder, levels) if blocked else []):
                if blocked and subject != rules.REMAINING and not code.startswith("SUPER-SUP-"):
                    continue
                findings.append({
                    "Level": level, "ErrorCode": code, "FilePath": str(folder / path).replace("/", "\\"),
                    "Description": f'"{subject}": something is unsafe.' if path else f"{subject}: hardcoded password in Key.",
                    "ActivityIdRef": designer, "ActivityDisplayName": subject if path else ""})
            # Advice from UiPath is not part of the check.
            findings.append({"Level": "Warning", "ErrorCode": "ST-USG-010", "FilePath": str(folder), "Description": "Not used."})
            findings = change("enforced" if blocked else "sample", findings)
            body = {"Result": "Success", "Code": "Analyze", "Data": {"Success": not blocked, "Findings": findings}}
            if blocked:
                body.update(Result="Failure", Code="AnalyzeRuleViolation", ErrorCode="execution_failed")
            return subprocess.CompletedProcess(args, int(blocked), json.dumps(body))

        with patch("subprocess.run", side_effect=run):
            problems = rules.analyze("uip", "config", self.root, folder)
        return problems + rules.leaks(self.root)

    def test_accepts_exactly_the_marked_activities(self):
        self.assertEqual(self.run_analysis(), [])
        self.assertEqual(sorted(path.name for path in self.root.glob("*.json")), [
            f"SuperRulesCSharpWindows8-{case}-{kind}.json" for case in ("enforced", "sample") for kind in ("analyze", "policy")])

    def test_locates_an_activity_by_name_when_the_designer_id_is_empty(self):
        self.assertEqual(self.run_analysis(lambda case, findings: [{**finding, "ActivityIdRef": ""} for finding in findings]), [])

    def test_describes_missing_unexpected_and_leaking_findings(self):
        extra = {"Level": "Warning", "ErrorCode": "SUPER-SEC-001", "FilePath": None, "Description": "No subject"}
        cases = {
            "missing": (lambda findings: findings[1:], ["missing"]),
            "unexpected": (lambda findings: [*findings, extra], ["unexpected"]),
            "duplicate": (lambda findings: [*findings, findings[0]], ["unexpected"]),
            "level": (lambda findings: [{**findings[0], "Level": "Information"}, *findings[1:]], ["missing", "unexpected"]),
            "file": (lambda findings: [{**findings[0], "FilePath": "Other.xaml"}, *findings[1:]], ["missing", "unexpected"]),
            "location": (lambda findings: [*findings[:1], {**findings[1], "ActivityIdRef": "Other_1"}, *findings[2:]],
                         ["missing", "unexpected"]),
            "other rule": (lambda findings: [*findings, {**extra, "Level": "Error", "ErrorCode": "ST-NMG-001"}], ["unexpected"]),
            "leak": (lambda findings: [{**findings[0], "Recommendation": rules.SECRETS["password"]}, *findings[1:]],
                     ["contains a credential"]),
        }
        for name, (change, words) in cases.items():
            with self.subTest(name), tempfile.TemporaryDirectory() as folder:
                self.root = Path(folder).resolve()
                problems = self.run_analysis(lambda case, findings: change(findings) if case == "sample" else findings)
                self.assertEqual(len(problems), len(words), problems)
                for problem, word in zip(problems, words):
                    self.assertIn(word, problem)
                    self.assertIn("SuperRulesCSharpWindows8", problem)

    def test_expects_the_prerelease_finding_only_for_a_prerelease(self):
        levels = {"SUPER-SUP-001": "Error", "SUPER-SUP-002": "Error"}
        for version, count in (("2.0.0", 1), ("2.0.0-ci.1", 2)):
            with self.subTest(version), tempfile.TemporaryDirectory() as folder:
                self.assertEqual(len(rules.packages(rules.project(Path(folder), "Portable", "CSharp", version), levels)), count)

    def test_a_suppression_that_is_ignored_fails_the_check(self):
        other = {"Level": "Error", "ErrorCode": "SUPER-SEC-004", "FilePath": "Main.xaml", "Description": '"SUPER-SEC-004 joined value": x'}
        problem, = self.run_analysis(lambda case, findings: [*findings, other] if case == "enforced" else findings)
        self.assertIn("SuperRulesCSharpWindows8 enforced: unexpected", problem)


if __name__ == "__main__":
    unittest.main()
