import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET
from zipfile import ZipFile

import check
import inject
from test_check import restore_assets


class InjectionTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def test_tool_bundles_the_same_portable_assemblies_as_the_workflows(self):
        packages = ("M.Super.Extensions.Core", "M.Super.Extensions.Abstractions")
        for package in packages:
            with ZipFile(self.root / f"{package}.2.0.0.nupkg", "w") as archive:
                archive.writestr(f"lib/net6.0/{package[2:]}.dll", package)
        for bad in (None, *packages):
            with self.subTest(stale=bad):
                with ZipFile(self.root / "M.Super.Cli.2.0.0.nupkg", "w") as archive:
                    for package in packages:
                        archive.writestr(f"tools/net10.0/any/{package[2:]}.dll",
                                         "stale" if package == bad else package)
                if bad:
                    with self.assertRaisesRegex(ValueError, bad):
                        inject.check_tool_bundle(self.root, "2.0.0")
                else:
                    inject.check_tool_bundle(self.root, "2.0.0")

    def test_complies_with_project_and_language_settings(self):
        for platform in ("Portable", "Windows"):
            for language, editor, operator in (("VisualBasic", "VB", "&"), ("CSharp", "C#", "+")):
                with self.subTest(platform=platform, language=language):
                    folder = inject.project(self.root, platform, language)
                    manifest = json.loads((folder / "project.json").read_bytes())
                    self.assertEqual((manifest["targetFramework"], manifest["dotNetVersion"]), (platform, "net8.0"))
                    self.assertEqual(manifest["expressionLanguage"], language)
                    self.assertEqual(manifest["dependencies"], {})
                    self.assertEqual([e["filePath"] for e in manifest["entryPoints"]], list(inject.ENTRIES))
                    case, = manifest["designOptions"]["fileInfoCollection"]
                    self.assertEqual(case["fileName"], "Tests/Check.xaml")
                    self.assertTrue(case["testCaseId"])
                    self.assertTrue((folder / "Workflows/Check.xaml").is_file())
                    main = ET.parse(folder / "Main.xaml")
                    designer = "{http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation}"
                    self.assertEqual(main.getroot().get(designer + "ExpressionActivityEditor.ExpressionActivityEditor"),
                                     editor)
                    self.assertEqual(main.find(".//{*}WriteLine").get("Text"), f'["Ticket " {operator} ticket]')
                    self.assertEqual([n.get("Id") for n in main.findall(".//{*}ViewStateData")],
                                     ["Sequence_1", "WriteLine_1"])
                    for target in inject.TARGETS:
                        self.assertIsNone(ET.parse(folder / target).find(".//{*}SuperInitialize"))

    def test_designer_ids_use_opening_tag_lines_and_are_unique_per_file(self):
        xaml = b'''<Sequence xmlns:s="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation">
  <WriteLine
      s:WorkflowViewState.IdRef="Log" />
  <SuperInitialize s:WorkflowViewState.IdRef="Attach" />
</Sequence>'''
        self.assertEqual(inject.locations(xaml), [(None, "Sequence", 1), ("Log", "WriteLine", 2),
                                                 ("Attach", "SuperInitialize", 4)])
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            inject.locations(xaml.replace(b"Attach", b"Log"))
        workflows = {path: xaml for path in inject.TARGETS}
        files = [{"path": path, "activities": [{"idRef": None, "line": 1, "file": path, "type": "Sequence"},
                                               {"idRef": "Log", "line": 2, "file": path, "type": "WriteLine"},
                                               {"idRef": "Attach", "line": 4, "file": path,
                                                "type": "Super.Extensions.SuperInitialize"}]}
                 for path in inject.TARGETS]
        report = {"projects": [{"files": files}]}
        inject.check_report(report, workflows, workflows)
        files[-1]["activities"][0]["line"] = 3
        with self.assertRaisesRegex(ValueError, "Tests/Check.xaml"):
            inject.check_report(report, workflows, workflows)

    def test_dry_runs_and_library_injection_cannot_write(self):
        folder = inject.project(self.root, "Portable", "VisualBasic", library=True)
        manifest = json.loads((folder / "project.json").read_bytes())
        self.assertEqual(manifest["designOptions"]["outputType"], "Library")
        for dry_run in (True, False):
            def mutate(tool, root, verb, *options, **kwargs):
                if verb == "inject" and ("--dry-run" in options) == dry_run:
                    (root / "Main.xaml").write_bytes(b"edited" if dry_run else b"edited twice")

            with patch.object(inject, "command", side_effect=mutate):
                with self.assertRaisesRegex(ValueError, "Dry run" if dry_run else "Modified library"):
                    inject.round_trip("super", folder, "2.0.0", library=True)

    def test_original_workflows_must_fail_analysis_and_injected_workflows_must_pass(self):
        folder = inject.project(self.root, "Windows", "CSharp")
        before = inject.snapshot(folder)
        main = folder / "Main.xaml"
        main.write_bytes(b"Injected bytes")
        manifest = json.loads(before["project.json"])
        manifest["dependencies"] = {check.EXTENSIONS: "[2.0.0]"}
        (folder / "project.json").write_text(json.dumps(manifest))
        for package in (check.SINK, check.EXTENSIONS, check.CORE, check.ABSTRACTIONS, check.ACTIVITIES):
            (self.root / f"{package}.2.0.0.nupkg").write_bytes(package.encode())
        assets = restore_assets(folder, self.root, "2.0.0")
        args = ("uip", "config", folder, before, check.package_hashes(self.root, "2.0.0"))
        errors = [{"Level": "Error", "ErrorCode": "SUPER-001", "FilePath": path} for path in inject.TARGETS]
        for original, injected in ((errors, []), ([], []), (errors, errors)):
            calls = []

            def invoke(cli, config, project, verb, *options):
                calls.append(verb)
                if verb == "analyze":
                    if main.read_bytes() == before["Main.xaml"]:
                        self.assertEqual(options, ("--policy-file-type", "Studio", "--policy-file", inject.POLICY))
                    else:
                        self.assertFalse(options)
                    (project.parent / f"{project.name}-analyze.json").write_text("{}")
                    return {"Findings": original if main.read_bytes() == before["Main.xaml"] else injected}
                if verb == "build":
                    self.assertEqual(main.read_bytes(), b"Injected bytes")

            with patch.object(check, "invoke", side_effect=invoke):
                if original and not injected:
                    inject.compile_project(*args)
                    self.assertEqual(calls, ["restore", "analyze", "build", "analyze"])
                else:
                    with self.assertRaises(RuntimeError):
                        inject.compile_project(*args)
                self.assertEqual(main.read_bytes(), b"Injected bytes")
        data = json.loads(assets.read_bytes())
        del data["targets"]["net8.0/win-x64"]["M.Super.Extensions.Core/2.0.0"]["runtime"]
        assets.write_text(json.dumps(data))
        with patch.object(check, "invoke") as invoke:
            with self.assertRaisesRegex(ValueError, "Missing runtime assembly"):
                inject.compile_project(*args)
            invoke.assert_called_once_with("uip", "config", folder, "restore")

    def test_policy_gate_checks_both_blockers_and_advisories_with_the_documented_rules(self):
        packages = (check.EXTENSIONS, check.CORE, check.ABSTRACTIONS)
        for package in packages:
            (self.root / f"{package}.2.0.0.nupkg").write_bytes(package.encode())
        hashes = check.package_hashes(self.root, "2.0.0", packages)
        cases = []

        def run(args, **kwargs):
            folder = Path(args[3])
            if args[2] == "restore":
                restore_assets(folder, self.root, "2.0.0")
                return subprocess.CompletedProcess(args, 0, '{"Result":"Success","Data":{"Success":true}}')
            self.assertEqual(args[:3], ["uip", "rpa", "analyze"])
            self.assertEqual(args[4:], ["--policy-file-type", "Studio", "--policy-file",
                                        str(check.ROOT / "docs/RuleConfig.json"), "--stop-on-rule-violation",
                                        "--log-level", "info", "--exclude-configured-sources",
                                        "--nuget-sources-config-path", "config", "--output", "json"])
            manifest = json.loads((folder / "project.json").read_bytes())
            main = ET.parse(folder / "Main.xaml")
            count = len(main.findall(".//{*}SuperInitialize"))
            findings = []
            if not manifest["dependencies"]:
                self.assertEqual(count, 0)
                cases.append("no-package")
                findings.append(("Error", "ST-USG-027", None))
            elif not count:
                cases.append("no-init")
                findings.append(("Error", "SUPER-001", str(folder / "Main.xaml")))
            elif count == 1:
                cases.append("good")
            else:
                cases.append("warnings")
                self.assertEqual(count, 2)
                self.assertIsNotNone(main.find(".//{*}Persist"))
                self.assertEqual(len(main.findall(".//{*}WriteLine[@DisplayName='Record progress']")), 2)
                loop = ET.parse(folder / "Loop.xaml")
                self.assertEqual(len(loop.findall(".//{*}SuperInitialize")), 1)
                self.assertIsNotNone(loop.find(".//{*}While/{*}SuperInitialize"))
                findings.extend([("Warning", "SUPER-002", "Loop.xaml"), ("Warning", "SUPER-004", "Main.xaml"),
                                 ("Information", "SUPER-009", "Main.xaml"), ("Warning", "SUPER-002", "Main.xaml")])
            blocked = any(level == "Error" for level, _, _ in findings)
            body = {"Result": "Success", "Code": "Analyze", "Data": {"Success": not blocked, "Findings": [
                {"Level": level, "ErrorCode": code, "FilePath": path} for level, code, path in findings]}}
            if blocked:
                body.update(Result="Failure", Code="AnalyzeRuleViolation", ErrorCode="execution_failed")
            return subprocess.CompletedProcess(args, int(blocked), json.dumps(body))

        with patch("subprocess.run", side_effect=run):
            inject.check_policy("uip", "config", self.root, "Portable", "2.0.0", hashes)
        self.assertCountEqual(cases, ["no-package", "no-init", "good", "warnings"])
        self.assertEqual(len(list(self.root.glob("*-analyze.json"))), 4)

    def test_policy_gate_rejects_wrong_exit_status_failure_reason_and_findings(self):
        response = {"Result": "Failure", "Code": "AnalyzeRuleViolation", "ErrorCode": "execution_failed",
                    "Data": {"Success": False, "Findings": [{"Level": "Error", "ErrorCode": "ST-USG-027"}]}}
        for exit_code, change in [(0, {}), (1, {"Code": "RestoreFailed"}), (1, {"ErrorCode": "other"}),
                                  (1, {"Data": {"Success": False, "Findings": []}})]:
            process = subprocess.CompletedProcess([], exit_code)
            with self.subTest(exit=exit_code, change=change), self.assertRaises(RuntimeError):
                with patch.object(check, "run_cli", return_value=(process, {**response, **change})):
                    inject.analyze_policy("uip", "config", self.root, "no-package", [("Error", "ST-USG-027", "")])
