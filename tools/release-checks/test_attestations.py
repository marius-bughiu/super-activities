"""Offline attestation contract tests with synthetic archives and test CLI responses."""

import hashlib
from io import BytesIO
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch
from urllib.error import HTTPError
from zipfile import ZipFile

import release
import verify


ID = "M.Super.Extensions"
VERSION = "2.0.0-rc.2"
BASE = f"{ID}.{VERSION}"
DLL = "lib/net6.0/Super.Extensions.dll"
NATIVE = "runtimes/win-x64/native/Native.dll"
REF = "refs/tags/M.Super.AppInsights.Activities-v2.0.1"
COMMIT = "ab" * 20


def component(name, data):
    return {"type": "file", "name": name, "hashes": [
        {"alg": "SHA-256", "content": hashlib.sha256(data).hexdigest()}]}


class AttestationTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.package = self.root / (BASE + ".nupkg")
        self.symbols = self.package.with_suffix(".snupkg")
        self.inventory = self.package.with_suffix(".cdx.json")
        self.symbols.write_bytes(b"symbols")
        self.files = {DLL: b"first", NATIVE: b"second"}
        self.archive(self.package)
        self.report = {"serialNumber": "urn:uuid:00112233-4455-6677-8899-aabbccddeeff",
                       "metadata": {"component": component(ID, self.package.read_bytes())},
                       "components": [component(name, data) for name, data in self.files.items()]}
        self.inventory.write_text(json.dumps(self.report))

    def archive(self, path, *, signed=False):
        with ZipFile(path, "w") as archive:
            for name, data in self.files.items():
                archive.writestr(name, data)
            if signed:
                archive.writestr(".signature.p7s", b"test signature")

    def test_subjects_cover_the_archive_and_every_dll(self):
        release.subjects(self.package, self.inventory)
        expected = {self.package.name: self.package.read_bytes(), **self.files}
        for kind in ("sbom", "provenance"):
            if kind == "provenance":
                expected.update({file.name: file.read_bytes() for file in (self.symbols, self.inventory)})
            lines = (self.root / (kind + ".sha256")).read_text().splitlines()
            self.assertCountEqual([hashlib.sha256(data).hexdigest() + "  " + name for name, data in expected.items()],
                                  lines)

    def test_mismatched_inventory_fails_before_upload(self):
        for bad in (dict(self.report, components=self.report["components"][:-1]),
                    dict(self.report, metadata={"component": component(ID, b"other")}),
                    dict(self.report, serialNumber=None)):
            self.inventory.write_text(json.dumps(bad))
            with self.assertRaises(ValueError):
                release.subjects(self.package, self.inventory)
            self.assertFalse((self.root / "provenance.sha256").exists())

    @patch("verify.subprocess.check_output")
    def test_bundles_enforce_signer_source_and_exact_predicate(self, command):
        bundle = self.root / "bundle"
        command.return_value = json.dumps([{"verificationResult": {"statement": {"predicate": self.report}}}])
        verify.attest(self.package, bundle, REF, COMMIT, inventory=self.report)
        args, = command.call_args.args
        self.assertIn("--deny-self-hosted-runners", args)
        for option, expected in {
                "--repo": verify.REPO, "--bundle": str(bundle), "--predicate-type": "https://cyclonedx.org/bom",
                "--signer-workflow": verify.REPO + "/.github/workflows/release.yml",
                "--source-ref": REF, "--source-digest": COMMIT}.items():
            self.assertEqual(expected, args[args.index(option) + 1])
        with self.assertRaisesRegex(ValueError, "Signed inventory differs"):
            verify.attest(self.package, bundle, REF, COMMIT, inventory={})
        command.side_effect = subprocess.CalledProcessError(1, ["gh"])
        with self.assertRaises(subprocess.CalledProcessError):
            verify.attest(self.package, bundle, REF, COMMIT)

    def check_release(self):
        def download(package, version, destination):
            self.archive(destination, signed=True)

        def record(file, bundle, ref, commit, *, inventory=None):
            self.assertEqual((REF, COMMIT), (ref, commit))
            self.calls.append((file.read_bytes(), bundle.name, inventory))

        self.calls = []
        with patch("verify.attest", record), patch("verify.download", download), patch("verify.subprocess.run") as run:
            verify.verify(self.root, self.root, ID, VERSION, REF, COMMIT)
            self.assertEqual(["dotnet", "nuget", "verify", "--all"], run.call_args.args[0][:4])
            self.assertTrue(run.call_args.kwargs["check"])

    def test_ci_archive_and_gallery_dlls_use_both_bundles(self):
        self.check_release()
        binaries = [self.package.read_bytes(), *self.files.values()]
        self.assertCountEqual(self.calls,
            [(data, BASE + ".provenance.sigstore.json", None)
             for data in binaries + [self.symbols.read_bytes(), self.inventory.read_bytes()]] +
            [(data, BASE + ".sbom.sigstore.json", self.report) for data in binaries])

    def test_missing_extra_or_different_gallery_dll_stops_release(self):
        files = self.files
        for self.files in ({DLL: files[DLL]}, {**files, "new.dll": b"unexpected"}, {**files, DLL: b"other"}):
            with self.assertRaisesRegex(ValueError, "NuGet.org DLL"):
                self.check_release()

    @patch("verify.time.sleep")
    @patch("verify.urlopen")
    def test_registration_delay_and_transport_errors(self, request, sleep):
        missing = HTTPError("url", 404, "missing", {}, None)
        request.side_effect = [missing, BytesIO(b"download")]
        path = self.root / "signed"
        verify.download(ID, VERSION, path)
        self.assertEqual(b"download", path.read_bytes())
        self.assertTrue(request.call_args.args[0].endswith("/m.super.extensions/2.0.0-rc.2/" +
                                                           BASE.lower() + ".nupkg"))
        sleep.assert_called_once_with(15)
        request.side_effect = HTTPError("url", 403, "forbidden", {}, None)
        with self.assertRaises(HTTPError):
            verify.download(ID, VERSION, path)
        request.side_effect = missing
        with patch("verify.time.monotonic", side_effect=[0, 601]), self.assertRaises(HTTPError):
            verify.download(ID, VERSION, path)


if __name__ == "__main__":
    unittest.main()
