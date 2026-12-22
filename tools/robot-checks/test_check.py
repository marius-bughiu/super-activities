import json
from pathlib import Path
import tempfile
import unittest
import xml.etree.ElementTree as ET
from zipfile import ZipFile

import check


class RobotCheckTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def test_reference_projects_run_the_same_work(self):
        for kind, count in (("Probe", 2), ("Control", 0), ("Missing", 0)):
            project = check.project(self.root, kind, "net10.0", "Portable", "2.0.0")
            dependencies = json.loads((project / "project.json").read_text())["dependencies"]
            self.assertEqual(dependencies, {} if kind == "Control" else {check.SINK: "[2.0.0]"})
            main = ET.parse(project / "Main.xaml")
            self.assertEqual(len(main.findall(".//{*}SuperInitialize")), count)
            self.assertEqual([node.get("Text") for node in main.findall(".//{*}WriteLine")],
                             [f"Checkpoint {step}" for step in range(1, 21)])

    def test_placement_project_declares_fixtures_and_excludes_same_named_child(self):
        project = check.project(self.root, "Placement", "net8.0", "Portable", "2.0.0")
        manifest = json.loads((project / "project.json").read_text())
        entries = manifest["entryPoints"]
        self.assertEqual(manifest["main"], "First.xaml")
        self.assertEqual(manifest["dependencies"], {check.SINK: "[2.0.0]"})
        self.assertCountEqual([entry["filePath"] for entry in entries],
                              ["First.xaml", "Late.xaml", "Branch.xaml", "FlowStart.xaml",
                               "FlowDisconnected.xaml", "MachineEntry.xaml", "MachineLate.xaml"])
        self.assertEqual(len({entry["uniqueId"] for entry in entries}), len(entries))
        for entry in entries:
            path = entry["filePath"]
            self.assertEqual((project / path).read_bytes(), (check.FIXTURES / path).read_bytes())
        child = ET.parse(project / "Sub/Late.xaml")
        self.assertEqual(child.getroot().get("{http://schemas.microsoft.com/winfx/2006/xaml}Class"), "Sub_Late")
        case, = manifest["designOptions"]["fileInfoCollection"]
        self.assertEqual(case["fileName"], "Tests/Late.xaml")
        self.assertTrue((project / case["fileName"]).is_file())

    def test_analyzer_success_flag_is_insufficient(self):
        data = {"Success": True, "Findings": [{"Level": "Error", "ErrorCode": "SUPER-001", "FilePath": "Main.xaml"}]}
        check.check_findings(data, self.root, ["Main.xaml"])
        with self.assertRaises(RuntimeError):
            check.check_findings(data, self.root, [])
        data["Findings"].append({"Level": "Critical", "ErrorCode": "OTHER"})
        with self.assertRaises(RuntimeError):
            check.check_findings(data, self.root, ["Main.xaml"])
        with self.assertRaises(RuntimeError):
            check.check_findings({"Findings": []}, self.root, ["Main.xaml"])

    def test_placement_findings_require_exact_paths_levels_and_counts(self):
        for folder in ("/tmp/Project", r"C:\work\Project"):
            with self.subTest(folder=folder):
                errors = [{"Level": "Error", "ErrorCode": "SUPER-001", "FilePath": path}
                          for path in (f"{folder}/Branch.xaml", "MachineLate.xaml", "Tests/Late.xaml",
                                       "FlowDisconnected.xaml", f"{folder}\\Late.xaml")]
                warning = {"Level": "Warning", "ErrorCode": "ST-MRD-002"}
                check.check_findings({"Findings": [warning, *errors]}, folder, check.PLACEMENT_ERRORS)
                for bad in (errors[:-1], errors + [errors[-1]], errors + [dict(errors[-1], Level="Warning")],
                            errors[:-1] + [dict(errors[-1], FilePath=f"{folder}/Sub/Late.xaml")],
                            errors[:-1] + [dict(errors[-1], FilePath="First.xaml")],
                            errors[:-1] + [dict(errors[-1], Level="Critical")],
                            errors[:-1] + [dict(errors[-1], ErrorCode="OTHER")]):
                    with self.subTest(findings=bad), self.assertRaises(RuntimeError):
                        check.check_findings({"Findings": bad}, folder, check.PLACEMENT_ERRORS)

    def test_pack_checks_target_manifest_and_workflow(self):
        folder = check.project(self.root, "Probe", "net8.0", "Windows", "2.0.0")
        path = self.root / "fixture.nupkg"
        data = {"PackagePath": str(path), "MinimumRobotVersion": "24.10"}
        for deps, tfm in (({}, "net8.0"), ({check.SINK: "[2.0.0]"}, "net10.0")):
            with ZipFile(path, "w") as archive:
                archive.writestr("content/project.json", json.dumps({"dependencies": deps}))
                archive.writestr(f"lib/{tfm}/{folder.name}.dll", b"fixture")
            with self.assertRaises(RuntimeError):
                check.check_pack(data, folder, "net8.0")
        with ZipFile(path, "w") as archive:
            archive.write(folder / "project.json", "content/project.json")
            archive.writestr(f"lib/net8.0-windows/{folder.name}.dll", b"fixture")
        check.check_pack(data, folder, "net8.0")
        with self.assertRaises(RuntimeError):
            check.check_pack(data, folder, "net10.0")
