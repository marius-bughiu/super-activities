"""Check the service runner with small fake services. Needs bash, curl and sha256sum."""
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest.mock import patch

# Becomes ready once it has written its process ID.
SERVICE = """
export FAKE_OUTPUT="$work/output"
start() { echo "service started"; exec sh -c 'echo $$ > "$FAKE_OUTPUT"; exec sleep 60'; }
ready() { [ -s "$FAKE_OUTPUT" ]; }
"""


class RunnerTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        shutil.copy(Path(__file__).with_name("run.sh"), self.root)
        (self.root / "fake").mkdir()

    def run_with(self, definition, command):
        (self.root / "fake/service.sh").write_text(definition, encoding="utf-8")
        return subprocess.run(["bash", self.root / "run.sh", "fake", "bash", "-c", command],
                              capture_output=True, text=True, timeout=30)

    def test_the_service_runs_only_for_the_command(self):
        result = self.run_with(SERVICE, 'cat "$FAKE_OUTPUT"; kill -0 "$(cat "$FAKE_OUTPUT")"; dirname "$FAKE_OUTPUT"')
        self.assertEqual((result.returncode, result.stderr), (0, ""))
        process, work = result.stdout.splitlines()
        self.assertFalse(Path(work).exists())
        with self.assertRaises(ProcessLookupError):
            os.kill(int(process), 0)

    def test_a_failed_command_keeps_its_exit_code_and_prints_the_log(self):
        result = self.run_with(SERVICE, "exit 7")
        self.assertEqual(result.returncode, 7)
        self.assertIn("service started", result.stdout)

    def test_a_download_must_match_its_checksum(self):
        file = self.root / "archive"
        file.write_bytes(b"content")
        for digest, code in ((hashlib.sha256(b"content").hexdigest(), 0), ("0" * 64, 1)):
            result = self.run_with(f'url="file://{file}"\nsha256={digest}\n{SERVICE}', "echo command ran")
            self.assertEqual(result.returncode, code, result.stderr)
            self.assertEqual("command ran" in result.stdout, code == 0)
            self.assertNotIn("service started", result.stdout)

    def test_a_service_that_stops_early_fails_at_once(self):
        result = self.run_with('start() { echo "bad configuration"; exit 3; }\nready() { false; }', "echo command ran")
        self.assertEqual(result.returncode, 1)
        self.assertIn("bad configuration", result.stdout)
        self.assertNotIn("command ran", result.stdout)

    def test_an_answer_from_another_program_does_not_hide_a_failed_start(self):
        result = self.run_with('start() { echo "port in use"; exit 3; }\nready() { sleep 0.5; }', "echo command ran")
        self.assertEqual(result.returncode, 1)
        self.assertIn("port in use", result.stdout)
        self.assertNotIn("command ran", result.stdout)

    def test_a_service_gets_ports_of_its_own(self):
        result = self.run_with(f'export PORTS="$(free_ports 2)"\n{SERVICE}', 'echo "$PORTS"')
        self.assertEqual((result.returncode, result.stderr), (0, ""))
        first, second = map(int, result.stdout.split())
        self.assertNotEqual(first, second)

    def test_a_service_can_set_its_own_time_limit(self):
        result = self.run_with('limit=1\nstart() { exec sleep 60; }\nready() { false; }', "echo command ran")
        self.assertEqual(result.returncode, 1)
        self.assertIn("not ready within 1 seconds", result.stderr)
        self.assertNotIn("command ran", result.stdout)

    def test_splunk_starts_only_for_somebody_who_accepted_its_terms(self):
        # This docker prints its arguments and never becomes healthy.
        docker = self.root / "docker"
        docker.write_text('#!/bin/sh\n[ "$1" = run ] && echo "docker $*"\nexit 3\n', encoding="utf-8")
        docker.chmod(0o755)
        definition = Path(__file__).with_name("splunk").joinpath("service.sh").read_text(encoding="utf-8")
        environment = {**os.environ, "PATH": f"{self.root}:{os.environ['PATH']}"}
        for answer in (None, "", "yes", "accepted"):
            with self.subTest(answer=answer):
                environment.pop("SUPER_SPLUNK_LICENSE", None)
                if answer is not None:
                    environment["SUPER_SPLUNK_LICENSE"] = answer
                with patch.dict(os.environ, environment, clear=True):
                    result = self.run_with(definition, "echo command ran")
                self.assertEqual(result.returncode, 1)
                self.assertEqual("--accept-license" in result.stdout, answer == "accepted", result.stdout)
                self.assertEqual("Splunk was not started" in result.stderr, answer != "accepted")
                self.assertNotIn("command ran", result.stdout)


if __name__ == "__main__":
    unittest.main()
