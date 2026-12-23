import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET

import check
import inject


class InjectionTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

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
        assets = folder / ".local/AllDependencies.json"
        assets.parent.mkdir()
        assets.write_text('{"libraries": {"M.Super.Extensions/2.0.0": {"sha512": "digest"}}}')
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
                args = ("uip", "config", folder, before, {"M.Super.Extensions/2.0.0": "digest"})
                if original and not injected:
                    inject.compile_project(*args)
                    self.assertEqual(calls, ["restore", "analyze", "build", "analyze"])
                else:
                    with self.assertRaises(RuntimeError):
                        inject.compile_project(*args)
                self.assertEqual(main.read_bytes(), b"Injected bytes")
