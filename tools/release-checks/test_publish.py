"""Use a fake NuGet registry and subprocess. These tests never upload a package."""

import gzip
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, call, patch
from urllib.error import HTTPError

import publish


BASE = "https://api.nuget.org/v3/registration5-gz-semver2/"
CORE = "M.Super.Core"
APP = "M.Super.Example.Activities"
OTHER = "M.Super.Other"
VERSION = "2.0.0-rc.1"


class RegistrationTests(unittest.TestCase):
    def setUp(self):
        publish.registrations.cache_clear()
        self.addCleanup(publish.registrations.cache_clear)

    @patch("publish.urlopen")
    def test_selects_semver_two_and_reads_compressed_registration_pages(self, get):
        page = BASE + "m.super.core/page/1.json"
        service = {"resources": [{"@type": "RegistrationsBaseUrl", "@id": "wrong"},
                                 {"@type": "RegistrationsBaseUrl/3.6.0", "@id": BASE}]}
        index = {"count": 2, "items": [
            {"count": 1, "items": [{"catalogEntry": {"id": CORE, "version": "1.0.0"}}]},
            {"@id": page}]}
        leaves = {"count": 1, "items": [
            {"catalogEntry": {"id": CORE, "version": VERSION.upper(), "listed": True}}]}
        response = get.return_value.__enter__.return_value
        response.headers = {"Content-Encoding": "gzip"}
        response.read.side_effect = [gzip.compress(json.dumps(obj).encode()) for obj in (service, index, leaves)]
        self.assertIs(publish.registration(CORE, VERSION), True)
        self.assertEqual(get.call_args_list, [call(url, timeout=15) for url in
                                              (publish.SOURCE, BASE + "m.super.core/index.json", page)])

    @patch("publish.registrations", return_value=BASE)
    @patch("publish.fetch")
    def test_inline_listing_status(self, fetch, _):
        entry = {"id": CORE, "version": VERSION}
        fetch.return_value = {"count": 1, "items": [{"count": 1, "items": [{"catalogEntry": entry}]}]}
        self.assertIs(publish.registration(CORE, VERSION), True)  # listed defaults to true
        self.assertIsNone(publish.registration(CORE, "2.0.0"))
        entry["published"] = "1900-01-01T00:00:00Z"
        self.assertIs(publish.registration(CORE, VERSION), False)
        entry.update(published="2026-03-04", listed=False)
        self.assertIs(publish.registration(CORE, VERSION), False)
        entry["listed"] = "False"
        with self.assertRaisesRegex(ValueError, "listed"):
            publish.registration(CORE, VERSION)
        with self.assertRaisesRegex(ValueError, "Wrong package"):
            publish.registration(APP, VERSION)
        fetch.return_value["items"][0]["count"] = 2
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            publish.registration(CORE, VERSION)

    @patch("publish.registrations", return_value=BASE)
    @patch("publish.fetch")
    def test_only_a_missing_index_counts_as_absent(self, fetch, _):
        missing = HTTPError(BASE, 404, "absent", None, None)
        busy = HTTPError(BASE, 429, "busy", None, None)
        fetch.side_effect = [missing, busy, {"count": 1, "items": [{"@id": BASE + "page"}]}, missing]
        self.assertIsNone(publish.registration(CORE, VERSION))
        with self.assertRaises(HTTPError):
            publish.registration(CORE, VERSION)
        with self.assertRaises(HTTPError):
            publish.registration(CORE, VERSION)


class PublishTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.plan = [{"id": CORE, "version": VERSION, "dependencies": {}},
                     {"id": APP, "version": VERSION, "dependencies": {CORE: VERSION, OTHER: "1.0.0"}}]
        for item in self.plan:
            package = item["id"]
            (self.root / package).mkdir()
            self.path(package).write_bytes(b"package")
            self.path(package).with_suffix(".snupkg").write_bytes(b"symbols")
        self.calls = Mock()
        for name in ("registration", "subprocess.run", "time.sleep", "time.monotonic"):
            replacement = patch("publish." + name)
            self.calls.attach_mock(replacement.start(), name.split(".")[-1])
            self.addCleanup(replacement.stop)
        key = patch.dict("os.environ", NUGET_API_KEY="test-value")
        key.start()
        self.addCleanup(key.stop)
        self.calls.monotonic.return_value = 0
        self.calls.sleep.side_effect = self.advance
        self.calls.run.return_value.returncode = 0

    def path(self, package):
        return self.root / package / f"{package}.{VERSION}.nupkg"

    def advance(self, seconds):
        self.calls.monotonic.return_value += seconds

    def publish(self):
        (self.root / "plan.json").write_text(json.dumps(self.plan), encoding="utf-8")
        publish.publish(self.root)

    def test_full_preflight_then_ordered_uploads_with_indexing_delay(self):
        self.calls.registration.side_effect = [None, None, None, True, None, True, True]
        self.publish()

        def upload(package):
            return call.run(["dotnet", "nuget", "push", str(self.path(package)),
                             "--source", publish.SOURCE, "--api-key", "test-value"])

        self.assertEqual([c for c in self.calls.mock_calls if c[0] != "monotonic"], [
            call.registration(CORE, VERSION), call.registration(APP, VERSION),
            call.registration(OTHER, "1.0.0"), call.sleep(15), call.registration(OTHER, "1.0.0"),
            upload(CORE), call.registration(CORE, VERSION), call.sleep(15),
            call.registration(CORE, VERSION), call.registration(OTHER, "1.0.0"), upload(APP)])

    def test_external_pin_unlisted_since_preflight_stops_the_dependent(self):
        self.calls.registration.side_effect = [None, None, True, True, False]
        with self.assertRaisesRegex(RuntimeError, f"{OTHER} 1.0.0 is unlisted"):
            self.publish()
        self.calls.run.assert_called_once()

    def test_unlisted_or_absent_external_pin_blocks_the_first_upload(self):
        for listed in (False, None):
            self.calls.registration.side_effect = lambda name, _: listed if name == OTHER else None
            with self.assertRaisesRegex(RuntimeError, f"Release {OTHER} first"):
                self.publish()
            self.calls.run.assert_not_called()
        self.assertEqual(self.calls.monotonic.return_value, 30)

    def test_already_uploaded_even_if_unlisted_is_not_silently_skipped(self):
        for listed in (False, True):
            self.calls.registration.side_effect = [None, listed]
            with self.assertRaisesRegex(RuntimeError, "already exists.*new commit"):
                self.publish()
            self.calls.run.assert_not_called()

    def test_members_must_be_unique_and_precede_consumers_with_the_right_version(self):
        core, app = self.plan
        for plan in ([], [core, core], [app, core], [core, dict(app, dependencies={CORE: "3.0.0"})],
                     [dict(core, version="1.0.0-rc.01")], [dict(core, id="M.Super.Core/../../")],
                     [dict(core, dependencies={CORE: VERSION})], [dict(core, version="../2.0.0")]):
            self.plan = plan
            with self.assertRaises(ValueError):
                self.publish()
        self.calls.registration.assert_not_called()
        self.calls.run.assert_not_called()

    def test_all_artifacts_required_before_uploading(self):
        self.path(APP).with_suffix(".snupkg").write_bytes(b"")
        with self.assertRaisesRegex(ValueError, "snupkg"):
            self.publish()
        self.calls.run.assert_not_called()

    def test_requires_the_publishing_grant(self):
        with patch.dict("os.environ", NUGET_API_KEY=""):
            with self.assertRaisesRegex(ValueError, "NUGET_API_KEY"):
                self.publish()
        self.calls.registration.assert_not_called()
        self.calls.run.assert_not_called()

    def test_stops_on_failed_upload_without_logging_the_key(self):
        self.calls.registration.side_effect = [None, None, True]
        self.calls.run.return_value.returncode = 1
        with self.assertRaisesRegex(RuntimeError, "Push failed") as error:
            self.publish()
        self.assertNotIn("test-value", str(error.exception))
        self.calls.run.assert_called_once()

    def test_missing_internal_pin_stops_before_dependent_at_shared_deadline(self):
        self.calls.registration.side_effect = [None, None, True, None, None]
        self.calls.run.side_effect = lambda args: self.advance(2399) or Mock(returncode=0)
        with self.assertRaisesRegex(RuntimeError, f"{CORE} {VERSION} is missing.*new commit"):
            self.publish()
        self.calls.run.assert_called_once()
        self.calls.sleep.assert_called_once_with(1)


if __name__ == "__main__":
    unittest.main()
