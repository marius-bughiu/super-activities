import os
from pathlib import Path
from subprocess import CompletedProcess
import unittest
from unittest.mock import patch

import check


class BindingTests(unittest.TestCase):
    def compare(self, target, code, output):
        standalone = CompletedProcess([], 0, "System.Diagnostics.DiagnosticSource=10.0.0.0", "")
        host = CompletedProcess([], code, output, "")
        with patch("subprocess.run", side_effect=[standalone, host]) as run, patch("builtins.print"):
            result = check.compare(Path("tmp"), target, "logs")
        for call in run.call_args_list:
            env = call.kwargs["env"]
            self.assertEqual(env["APPLICATIONINSIGHTS_STATSBEAT_DISABLED"], "true")
            self.assertEqual(env["APPLICATIONINSIGHTS_SDKSTATS_DISABLED_ALL"], "true")
            self.assertNotIn("APPLICATIONINSIGHTS_CONNECTION_STRING", env)
        return result

    @patch.dict(os.environ, {"APPLICATIONINSIGHTS_CONNECTION_STRING": "ignored"})
    def test_preloaded_conflict_requires_the_expected_assembly_and_version(self):
        prefix = "DiagnosticSource=8.0.0.0 FileLoadException requested "
        self.assertTrue(self.compare("net8.0", 2, prefix + "System.Diagnostics.DiagnosticSource, Version=10.0.0.0,"))
        self.assertFalse(self.compare("net8.0", 2, prefix + "System.Diagnostics.DiagnosticSource, Version=11.0.0.0,"))
        self.assertFalse(self.compare("net8.0", 2, prefix + "Other, Version=10.0.0.0,"))
        self.assertFalse(self.compare("net8.0", 1, "Error"))

    def test_new_success_also_requires_review(self):
        self.assertFalse(self.compare("net8.0", 0, "DiagnosticSource=8.0.0.0 Workflow completed"))
        self.assertTrue(self.compare("net10.0", 0, "DiagnosticSource=10.0.0.0 Workflow completed"))
