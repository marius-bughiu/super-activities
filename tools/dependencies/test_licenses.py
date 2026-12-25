from contextlib import redirect_stdout
from io import StringIO
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from licenses import EXCEPTIONS, check, permits


class LicenseTests(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        (self.root / "super-activities.slnx").write_text(
            '<Solution><Folder><Project Path="src/App.csproj"/>'
            '<Project Path="tests/Test.csproj"/></Folder></Solution>'
        )
        self.lock("src", {"App": {"type": "Project"}, "Example": {"type": "Direct", "resolved": "1.0.0"}})
        self.lock("tests", {"example": {"type": "Direct", "resolved": "1.0.0"}})

    def lock(self, folder, group):
        path = self.root / folder / "packages.lock.json"
        path.parent.mkdir(exist_ok=True)
        path.write_text(json.dumps({"dependencies": {"net8.0": group, "net10.0": group}}))

    def manifest(self, name, version, license_xml):
        folder = self.root / ".nuget/packages" / name.lower() / version
        folder.mkdir(parents=True, exist_ok=True)
        (folder / (name.lower() + ".nuspec")).write_text(
            f'<package xmlns="urn:nuget"><metadata><id>{name}</id><version>{version}</version>'
            f'{license_xml}</metadata></package>'
        )

    def run_check(self, expected):
        output = StringIO()
        with redirect_stdout(output):
            self.assertEqual(expected, check(self.root, "MIT, Apache-2.0", ", ".join(EXCEPTIONS)))
        return output.getvalue()

    def test_allowed_alternatives_and_required_terms(self):
        allowed = {"mit", "apache-2.0"}
        for expression, expected in (
            ("MIT AND Apache-2.0", True),
            ("GPL-3.0-only OR MIT", True),
            ("(MIT OR GPL-3.0-only) AND Apache-2.0", True),
            ("MIT OR Apache-2.0 AND GPL-3.0-only", True),
            ("(MIT OR Apache-2.0) AND GPL-3.0-only", False),
            ("MIT WITH Example-exception", False),
        ):
            with self.subTest(expression=expression):
                self.assertEqual(expected, permits(expression, allowed))
        with self.assertRaises(ValueError):
            permits("MIT OR (Apache-2.0", allowed)

    def test_rejects_transitive_version_even_when_another_version_passes(self):
        self.manifest("Example", "1.0.0", '<license type="expression">MIT</license>')
        self.manifest("Example", "2.0.0", '<license type="expression">GPL-3.0-only</license>')
        self.lock("tests", {"Example": {"type": "Transitive", "resolved": "2.0.0"}})
        output = self.run_check(1)
        self.assertIn("Rejected Example 2.0.0 GPL-3.0-only", output)
        self.assertIn("Checked 2 locked", output)

    def test_url_file_and_missing_license_require_manual_review(self):
        for node, detail in (
            ("<licenseUrl>https://example.test/terms</licenseUrl>", "https://example.test/terms"),
            ('<license type="file">LICENSE</license>', "LICENSE"),
            ("", "missing license"),
        ):
            with self.subTest(node=node):
                self.manifest("Example", "1.0.0", node)
                output = self.run_check(0)
                self.assertEqual(1, output.count("Manual review"))
                self.assertIn(detail, output)
                self.assertIn("Checked 1 locked", output)

    def test_exception_applies_only_to_the_viewmodels_id(self):
        known = "System.Activities.ViewModels"
        other = known + ".Extra"
        self.lock("tests", {name: {"type": "Direct", "resolved": "1.0.0"} for name in (known, other)})
        self.manifest("Example", "1.0.0", '<license type="expression">MIT</license>')
        for name in (known, other):
            self.manifest(name, "1.0.0", '<license type="expression">LicenseRef-Custom</license>')
        output = self.run_check(1)
        self.assertIn(f"Exception {known} 1.0.0", output)
        self.assertIn(f"Rejected {other} 1.0.0", output)
        for exceptions in ("pkg:nuget/Example", ",".join([*EXCEPTIONS, "pkg:nuget/Example"]), ",".join(EXCEPTIONS[1:]), ""):
            with self.subTest(exceptions=exceptions), self.assertRaises(ValueError):
                check(self.root, "MIT", exceptions)

    def test_exception_with_a_version_needs_a_review_of_each_update(self):
        entry = next(item for item in EXCEPTIONS if item.startswith("pkg:nuget/") and "@" in item)
        name, version = entry.removeprefix("pkg:nuget/").split("@")
        self.manifest("Example", "1.0.0", '<license type="expression">MIT</license>')
        for resolved, outcome, expected in ((version, "Exception", 0), ("99.0.0", "Rejected", 1)):
            with self.subTest(resolved=resolved):
                self.lock("tests", {name: {"type": "Transitive", "resolved": resolved}})
                self.manifest(name, resolved, "<licenseUrl>https://example.test/terms</licenseUrl>")
                self.assertIn(f"{outcome} {name} {resolved} ", self.run_check(expected))
        # A license that everybody may use needs no exception.
        self.manifest(name, "99.0.0", '<license type="expression">MIT</license>')
        self.assertNotIn(name, self.run_check(0))

    def test_missing_manifest_or_lock_fails(self):
        with self.assertRaises(FileNotFoundError):
            self.run_check(0)
        (self.root / "tests/packages.lock.json").unlink()
        self.manifest("Example", "1.0.0", '<license type="expression">MIT</license>')
        with self.assertRaises(FileNotFoundError):
            self.run_check(0)
