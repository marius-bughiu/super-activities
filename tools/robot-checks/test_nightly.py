import contextlib
import hashlib
import io
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

import check
import nightly
from test_check import restore_assets
import test_evidence as logs


VERSION = "2.0.0-robot.47.1"


class NightlyTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        self.observer = self.folder / "Super.RobotProbe.dll"
        self.observer.write_bytes(b"observer")
        with ZipFile(self.folder / f"{check.SINK}.{VERSION}.nupkg", "x") as package:
            package.writestr("lib/net6.0/Super.AppInsights.Activities.dll", b"sink")
        for package in (check.EXTENSIONS, check.CORE, check.ABSTRACTIONS, check.ACTIVITIES):
            (self.folder / f"{package}.{VERSION}.nupkg").write_bytes(b"fixture")
        self.inventory = (logs.INVENTORY.replace("A" * 64, hashlib.sha256(b"observer").hexdigest())
                          .replace("B" * 64, hashlib.sha256(b"sink").hexdigest()))
        self.start = []
        self.failure = None

    def cli(self, args, folder):
        self.assertNotIn("--remote", args)
        if args[1] == "--version":
            result = nightly.CLI_VERSION
        elif args[2] == "restore":
            self.assertIn("--exclude-configured-sources", args)
            self.assertTrue(Path(args[args.index("--nuget-sources-config-path") + 1]).is_file())
            path = restore_assets(folder, self.folder, VERSION)
            if self.failure in (check.ABSTRACTIONS, check.CORE) and "Evidence" in folder.name:
                assets = json.loads(path.read_text())
                assets["libraries"][f"{self.failure}/{VERSION}"]["sha512"] = logs.PRIVATE
                path.write_text(json.dumps(assets))
            result = json.dumps({"Result": "Success", "Data": {"Success": self.failure != "restore"}})
        else:
            self.assertEqual(args[2], "run")
            self.assertEqual(args[args.index("--execution-log-level") + 1], "Trace")
            self.assertEqual(Path(args[args.index("--project-dir") + 1]), folder)
            self.assertEqual(Path(args[args.index("--file-path") + 1]), folder / "Main.xaml")
            self.start.append(folder.name)
            if self.failure == "timeout":
                raise subprocess.TimeoutExpired(args, 240, output=logs.PRIVATE)
            if self.failure == "cli":
                raise subprocess.CalledProcessError(1, args, stderr=logs.PRIVATE)
            lines = logs.CHECKPOINTS
            if "Evidence" in folder.name:
                lines = lines + [logs.startup(self.inventory)] + logs.EVENTS
            elif "Retry" in folder.name:
                lines = logs.ATTEMPTS + logs.WARNINGS
            result = "\n".join([*lines, logs.response()])
        return subprocess.CompletedProcess(args, 0, stdout=result, stderr=logs.PRIVATE)

    def generate(self, success):
        path = self.folder / "results.json"
        args = ["nightly.py", "--feed", str(self.folder), "--version", VERSION,
                "--observer", str(self.observer), "--report", str(path)]
        console = io.StringIO()
        with (patch("sys.argv", args), patch("sys.platform", "win32"), patch.dict("os.environ", ROBOT_BUILD="24.10.11"),
              patch("shutil.which", return_value="uip"), patch.object(nightly, "command", side_effect=self.cli),
              patch("subprocess.check_output", return_value="a" * 40), contextlib.redirect_stdout(console)):
            if success:
                nightly.main()
            else:
                with self.assertRaises(SystemExit) as error:
                    nightly.main()
                self.assertNotIn(logs.PRIVATE, str(error.exception))
        raw = path.read_text(encoding="utf-8")
        self.assertNotIn(logs.PRIVATE, console.getvalue() + raw)
        self.assertNotIn(str(self.folder), raw)
        report = json.loads(raw)
        self.assertEqual(report["status"], "passed" if success else "failed")
        return report["cases"]

    def test_both_project_types_run_all_three_fixtures(self):
        cases = self.generate(True)
        expected = [(p, k) for p in ("Windows", "Portable") for k in ("Control", "Evidence", "Retry")]
        self.assertEqual([(case["platform"], case["fixture"]) for case in cases], expected)
        self.assertEqual(self.start, [f"Super{k}{p}8" for p, k in expected])
        self.assertTrue(all(case["status"] == "passed" for case in cases))

    def test_stale_assembly_fails_both_evidence_runs(self):
        self.observer.write_bytes(b"changed")
        cases = self.generate(False)
        self.assertEqual([case["fixture"] for case in cases if case["status"] == "invalid-evidence"],
                         ["Evidence", "Evidence"])

    def test_timeout_prevents_overlapping_jobs(self):
        self.failure = "timeout"
        self.assertEqual([case["status"] for case in self.generate(False)], ["timeout"])
        self.assertEqual(self.start, ["SuperControlWindows8"])

    def test_stale_contracts_prevent_execution_after_successful_restore(self):
        self.failure = check.ABSTRACTIONS
        self.assert_no_evidence_runs()

    def test_stale_core_prevents_execution_after_successful_restore(self):
        self.failure = check.CORE
        self.assert_no_evidence_runs()

    def assert_no_evidence_runs(self):
        cases = self.generate(False)
        self.assertEqual([case["fixture"] for case in cases if case["status"] == "invalid-evidence"],
                         ["Evidence", "Evidence"])
        self.assertFalse(any("Evidence" in name for name in self.start))

    def test_unsuccessful_restore_never_executes(self):
        self.failure = "restore"
        self.assertEqual([case["status"] for case in self.generate(False)], ["invalid-evidence"] * 6)
        self.assertEqual(self.start, [])

    def test_cli_failure_does_not_expose_raw_logs(self):
        self.failure = "cli"
        self.assertEqual([case["status"] for case in self.generate(False)], ["cli-failed"] * 6)
