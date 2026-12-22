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

    def test_analyzer_success_flag_is_insufficient(self):
        data = {"Success": True, "Findings": [{"Level": "Error", "ErrorCode": "SUPER-001"}]}
        check.check_findings(data, True)
        with self.assertRaises(RuntimeError):
            check.check_findings(data, False)
        data["Findings"].append({"Level": "Critical", "ErrorCode": "OTHER"})
        with self.assertRaises(RuntimeError):
            check.check_findings(data, True)
        with self.assertRaises(RuntimeError):
            check.check_findings({"Findings": []}, True)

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
