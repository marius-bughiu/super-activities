import os
from pathlib import Path
from subprocess import CompletedProcess
import unittest
from unittest.mock import patch

import check


class BindingTests(unittest.TestCase):
    def compare(self, target, code, output, name="logs", standalone=10):
        standalone = CompletedProcess([], 0, f"System.Diagnostics.DiagnosticSource={standalone}.0.0.0", "")
        host = CompletedProcess([], code, output, "")
        with patch("subprocess.run", side_effect=[standalone, host]) as run, patch("builtins.print"):
            result = check.compare(Path("tmp"), target, name)
        for call in run.call_args_list:
            env = call.kwargs["env"]
            self.assertEqual(env["APPLICATIONINSIGHTS_STATSBEAT_DISABLED"], "true")
            self.assertEqual(env["APPLICATIONINSIGHTS_SDKSTATS_DISABLED_ALL"], "true")
            self.assertNotIn("APPLICATIONINSIGHTS_CONNECTION_STRING", env)
            self.assertNotIn("OTEL_EXPORTER_OTLP_HEADERS", env)
        return result

    @patch.dict(os.environ, {"APPLICATIONINSIGHTS_CONNECTION_STRING": "ignored", "OTEL_EXPORTER_OTLP_HEADERS": "ignored"})
    def test_preloaded_conflict_requires_the_expected_assembly_and_version(self):
        prefix = "DiagnosticSource=8.0.0.0 FileLoadException requested "
        self.assertTrue(self.compare("net8.0", 2, prefix + "System.Diagnostics.DiagnosticSource, Version=10.0.0.0,"))
        self.assertFalse(self.compare("net8.0", 2, prefix + "System.Diagnostics.DiagnosticSource, Version=11.0.0.0,"))
        self.assertFalse(self.compare("net8.0", 2, prefix + "Other, Version=10.0.0.0,"))
        self.assertFalse(self.compare("net8.0", 1, "Error"))

    def test_super_exporter_must_load_with_the_library_of_every_runtime(self):
        for target, major in check.TARGETS.items():
            with self.subTest(target=target):
                loaded = f"DiagnosticSource={major}.0.0.0 "
                conflict = loaded + "FileLoadException requested System.Diagnostics.DiagnosticSource, Version=11.0.0.0,"
                self.assertTrue(self.compare(target, 0, loaded + "Workflow completed", "super", major))
                self.assertFalse(self.compare(target, 2, conflict, "super", major))
                self.assertFalse(self.compare(target, 0, loaded + "Workflow completed", "super", major + 1))

    def test_new_success_also_requires_review(self):
        self.assertFalse(self.compare("net8.0", 0, "DiagnosticSource=8.0.0.0 Workflow completed"))
        self.assertTrue(self.compare("net10.0", 0, "DiagnosticSource=10.0.0.0 Workflow completed"))
