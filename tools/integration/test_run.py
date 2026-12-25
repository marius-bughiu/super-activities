"""Check the service runner with small fake services. Needs bash, curl and sha256sum."""
import hashlib
import os
from pathlib import Path
import re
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

    def test_prometheus_starts_with_its_receiver_and_without_feature_flags(self):
        # An archive with the same layout as the real one, and a program that prints its arguments.
        folder = self.root / "prometheus-0.0.0.linux-amd64"
        folder.mkdir()
        program = folder / "prometheus"
        program.write_text('#!/bin/sh\necho "prometheus $*"\nexec sleep 60\n', encoding="utf-8")
        program.chmod(0o755)
        archive = self.root / "archive"
        subprocess.run(["tar", "-czf", archive, "-C", self.root, folder.name], check=True)
        definition = Path(__file__).with_name("prometheus").joinpath("service.sh").read_text(encoding="utf-8")
        self.assertIn('/v$version/prometheus-$version.linux-amd64.tar.gz"', definition)
        local = re.sub(r"(?m)^sha256=[0-9a-f]{64}$", "sha256=" + hashlib.sha256(archive.read_bytes()).hexdigest(),
                       re.sub(r'(?m)^url=.*$', f'url="file://{archive}"', definition))
        self.assertNotEqual(local, definition)
        # Its readiness check calls the port that the test gets.
        port = '[ "$SUPER_PROMETHEUS_PORT" -gt 0 ] && grep -q "listen-address=127.0.0.1:$SUPER_PROMETHEUS_PORT " "$work/service.log"'
        result = self.run_with(local + f"\nready() {{ {port}; }}\nexport LOG=\"$work/service.log\"", 'cat "$LOG"')
        self.assertEqual((result.returncode, result.stderr), (0, ""))
        self.assertIn("--web.enable-otlp-receiver", result.stdout)
        self.assertIn("/fake/prometheus.yml", result.stdout)
        self.assertNotIn("--enable-feature", result.stdout)
        # Another archive never starts.
        result = self.run_with(re.sub(r'(?m)^url=.*$', f'url="file://{archive}"', definition), "echo command ran")
        self.assertEqual((result.returncode, "command ran" in result.stdout), (1, False))

    def program(self, name, script):
        """Put a small program in front of the real one."""
        path = self.root / name
        path.write_text(f"#!/bin/sh\n{script}\n", encoding="utf-8")
        path.chmod(0o755)
        return {**os.environ, "PATH": f"{self.root}:{os.environ['PATH']}"}

    def test_a_licensed_service_starts_only_for_somebody_who_accepted_its_terms(self):
        # This docker prints its arguments and never runs a container.
        environment = self.program("docker", '[ "$1" = run ] || exit 0\necho "docker $*"\nexit 3')
        for service, variable, consent, refusal in (
                ("splunk", "SUPER_SPLUNK_LICENSE", "--accept-license", "Splunk was not started"),
                ("service-bus", "SUPER_SERVICE_BUS_EMULATOR_LICENSE", "ACCEPT_EULA=Y", "The emulator was not started")):
            definition = Path(__file__).with_name(service).joinpath("service.sh").read_text(encoding="utf-8")
            for answer in (None, "", "yes", "ACCEPT_EULA=Y", "accepted"):
                with self.subTest(service=service, answer=answer):
                    environment.pop(variable, None)
                    if answer is not None:
                        environment[variable] = answer
                    with patch.dict(os.environ, environment, clear=True):
                        result = self.run_with(definition, "echo command ran")
                    self.assertEqual(result.returncode, 1)
                    self.assertEqual(consent in result.stdout, answer == "accepted", result.stdout)
                    self.assertEqual(refusal in result.stderr, answer != "accepted")
                    self.assertNotIn("command ran", result.stdout)

    def test_both_containers_of_the_service_bus_emulator_are_removed(self):
        calls = self.root / "calls"
        self.program("curl", "exit 0")
        environment = self.program("docker", f'echo "$*" >> "{calls}"\n[ "$1 $2" != "run --name" ] || exec sleep 60')
        definition = Path(__file__).with_name("service-bus").joinpath("service.sh").read_text(encoding="utf-8")
        with patch.dict(os.environ, {**environment, "SUPER_SERVICE_BUS_EMULATOR_LICENSE": "accepted"}):
            result = self.run_with(definition, f'echo "$SUPER_SERVICE_BUS_EMULATOR"; until grep -qs "run --name" "{calls}"; do sleep 0.1; done')
        self.assertEqual((result.returncode, result.stdout, result.stderr), (0, "localhost\n", ""))
        network, database, emulator, *cleanup = calls.read_text(encoding="utf-8").splitlines()
        name = network.removeprefix("network create ")
        self.assertIn(f"--name {name}-sql ", database)
        self.assertIn(f"--name {name} ", emulator)
        # The password is not an argument, where other users of the machine could read it.
        self.assertNotIn("Aa1-", database + emulator)
        self.assertEqual(cleanup[1:], [f"rm --force {name} {name}-sql", f"network rm {name}"])

    def test_brokers_are_open_on_this_machine_only(self):
        # Docker accepts connections before the broker does, so the first one gets no answer.
        broker = self.root / "broker.py"
        broker.write_text("""import re, socket, sys
with socket.create_server(("127.0.0.1", int(re.search(r"127.0.0.1:([0-9]+):", " ".join(sys.argv))[1]))) as server:
    for answer in (b"", b"\\1"):
        with server.accept()[0] as client:
            client.sendall(answer if client.recv(8) == b"AMQP\\0\\0\\x09\\x01" else b"unexpected")
""", encoding="utf-8")
        for service, variable, program in (("kafka", "SUPER_KAFKA_SERVERS", ""),
                                           ("rabbitmq", "SUPER_RABBITMQ_PORT", f'python3 -I "{broker}" "$@"')):
            with self.subTest(service=service):
                calls = self.root / service
                environment = self.program("docker", f'[ "$1" = run ] || exit 0\necho "$*" > "{calls}"\n{program}\nexec sleep 60')
                definition = Path(__file__).with_name(service).joinpath("service.sh").read_text(encoding="utf-8")
                with patch.dict(os.environ, environment):
                    result = self.run_with(definition, f'echo "${variable}"; until [ -s "{calls}" ]; do sleep 0.1; done')
                self.assertEqual((result.returncode, result.stderr), (0, ""))
                port = result.stdout.strip().split(":")[-1]
                run = calls.read_text(encoding="utf-8")
                self.assertIn(f"-p 127.0.0.1:{port}:", run)
                self.assertRegex(run, r"@sha256:[0-9a-f]{64}$")


if __name__ == "__main__":
    unittest.main()
