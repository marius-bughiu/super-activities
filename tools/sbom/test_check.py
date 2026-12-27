"""Exercise the CI fetch paths without network access or UiPath."""
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import check


class SchemaTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.reports = self.root / "reports"
        self.fetches = []
        self.failure = None
        self.validations = 0

    def run_command(self, cmd, *, timeout, check, cwd=None):
        self.assertTrue(check)
        if cmd[0] == "dotnet":
            self.assertEqual(self.reports.resolve(), Path(cmd[-1]))
            self.validations += 1
            if not self.fetches:
                self.assertEqual(self.root.resolve(), Path(cmd[-2]))
            else:
                schemas = Path(cmd[-2])
                files = list(schemas.glob("*/*.json"))
                self.assertEqual(8, len(files))
                self.assertTrue(all(path.read_bytes() == b"complete" for path in files))
            return
        self.assertEqual("curl", cmd[0])
        self.assertLessEqual(timeout, 90)
        url = cmd[-1]
        self.fetches.append(url)
        path = Path(cmd[cmd.index("-o") + 1])
        if len(self.fetches) == 1 and self.failure:
            path.write_bytes(b"partial")
            raise self.failure
        self.assertFalse(path.exists())
        path.write_bytes(b"complete")

    def test_normal_downloads_only_use_raw_host(self):
        with patch("subprocess.run", self.run_command):
            check.validate_schemas(None, self.reports)
        self.assertEqual(8, len(self.fetches))
        self.assertTrue(all(url.startswith("https://raw.githubusercontent.com/") for url in self.fetches))
        self.assertEqual(1, self.validations)

    def test_same_file_and_ref_on_http_failure_partial_response_or_timeout(self):
        for exc in (subprocess.CalledProcessError(22, "curl"), subprocess.CalledProcessError(18, "curl"),
                    subprocess.TimeoutExpired("curl", 45)):
            with self.subTest(error=exc), patch("subprocess.run", self.run_command):
                self.fetches.clear()
                self.validations = 0
                self.failure = exc
                check.validate_schemas(None, self.reports)
                self.assertEqual(9, len(self.fetches))
                self.assertEqual("https://api.github.com/repos/CycloneDX/specification/"
                                 "contents/schema/bom-1.6.schema.json?ref=1.6", self.fetches[1])
                self.assertEqual(1, self.validations)

    def test_spdx_uses_its_own_tag_and_directory(self):
        with patch("subprocess.run", side_effect=[subprocess.CalledProcessError(22, "curl"), None]) as run:
            check.fetch_schema(self.root / "spdx-schema.json", "spdx/spdx-spec", "v2.3", "schemas")
        self.assertEqual("https://api.github.com/repos/spdx/spdx-spec/contents/schemas/spdx-schema.json?ref=v2.3",
                         run.call_args.args[0][-1])

    def test_missing_on_both_hosts_stops_before_validation(self):
        with patch("subprocess.run", side_effect=subprocess.CalledProcessError(22, "curl")) as run:
            with self.assertRaises(subprocess.CalledProcessError):
                check.validate_schemas(None, self.reports)
        self.assertEqual(["curl", "curl"], [call.args[0][0] for call in run.call_args_list])

    def test_offline_schema_directory_is_passed_directly_to_validator(self):
        with patch("subprocess.run", self.run_command):
            check.validate_schemas(self.root, self.reports)
        self.assertEqual([], self.fetches)
        self.assertEqual(1, self.validations)

    def test_digest_or_schema_failure_is_final(self):
        def reject(cmd, **kwargs):
            self.run_command(cmd, **kwargs)
            if cmd[0] == "dotnet":
                raise subprocess.CalledProcessError(1, "dotnet")

        with patch("subprocess.run", reject), self.assertRaises(subprocess.CalledProcessError):
            check.validate_schemas(None, self.reports)
        self.assertEqual(8, len(self.fetches))
        self.assertEqual(1, self.validations)
