"""Verify manifest and workflow changes without touching the checkout."""

import json
from pathlib import Path
import tempfile
import unittest

import manifest


CORE = "M.Super.Extensions"
SINK = "M.Super.Sample.Activities"


class ManifestTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.file = self.root / ".github/release.json"
        self.file.parent.mkdir()
        self.packages = {SINK: [CORE], CORE: []}
        self.project(CORE)
        self.project(SINK, r"..\Super.Extensions\Super.Extensions.csproj")

    def project(self, package, ref=None):
        name = package.removeprefix("M.")
        path = self.root / "src" / name / f"{name}.csproj"
        path.parent.mkdir(parents=True, exist_ok=True)
        reference = f'<ProjectReference Include="{ref}" />' if ref else ""
        path.write_text(f"""<Project><PropertyGroup>
            <PackageId>{package}</PackageId>
            <MinVerTagPrefix>{package}-v</MinVerTagPrefix>
            <MinVerMinimumMajorMinor>2.0</MinVerMinimumMajorMinor>
            </PropertyGroup><ItemGroup>{reference}</ItemGroup></Project>""")
        return path

    def load(self, **train):
        self.file.write_text(json.dumps({"packages": self.packages, "train": train}))
        return manifest.load(self.root)

    def test_orders_dependencies_before_consumers(self):
        result = self.load(**{SINK: "3.0.0-rc.3", CORE: "2.0.0"})
        self.assertEqual([CORE, SINK], manifest.order(result["packages"]))
        self.assertEqual("3.0.0-rc.3", result["train"][SINK])
        self.assertEqual({}, self.load()["train"])

    def test_duplicate_keys_cannot_silently_replace_a_version(self):
        self.file.write_text(f'{{"train":{{"{CORE}":"2.0.0","{CORE}":"3.0.0"}}}}')
        with self.assertRaisesRegex(ValueError, "Duplicate key"):
            manifest.load(self.root)

    def test_bad_graph(self):
        for deps in [[SINK], ["M.Super.Unknown"], [CORE, CORE], [], CORE]:
            self.packages[SINK] = deps
            with self.subTest(deps=deps), self.assertRaises(ValueError):
                self.load()

    def test_tool_bundles_only_the_expected_direct_project_without_a_package_pin(self):
        self.packages.update({manifest.CLI: [], manifest.CORE: [manifest.ABSTRACTIONS], manifest.ABSTRACTIONS: []})
        self.project(manifest.ABSTRACTIONS)
        self.project(manifest.CORE, "../Super.Extensions.Abstractions/Super.Extensions.Abstractions.csproj")
        path = self.project(manifest.CLI, "../Super.Extensions.Core/Super.Extensions.Core.csproj")
        with self.assertRaisesRegex(ValueError, "must bundle"):
            self.load()
        text = path.read_text().replace("<PropertyGroup>", "<PropertyGroup><PackAsTool>true</PackAsTool>")
        path.write_text(text)
        self.assertEqual([], self.load()["packages"][manifest.CLI])
        self.packages[manifest.CLI] = [manifest.CORE]
        with self.assertRaisesRegex(ValueError, "must bundle"):
            self.load()
        self.packages[manifest.CLI] = []
        path.write_text(text.replace("Super.Extensions.Core", "Super.Extensions.Abstractions"))
        with self.assertRaisesRegex(ValueError, "ProjectReferences"):
            self.load()

    def test_new_projects_and_prefix_changes_need_review(self):
        path = self.project(CORE)
        path.write_text(path.read_text().replace(CORE + "-v", CORE + "-other"))
        with self.assertRaisesRegex(ValueError, "tag prefix"):
            self.load()
        self.project(CORE)
        self.project("M.Super.Other.Activities")
        with self.assertRaisesRegex(ValueError, "Package list"):
            self.load()

    def test_train_requires_known_packages_and_eligible_versions(self):
        for version in [None, "1.9.9", "2.0", "02.0.0", "2.0.0-rc.01", "2.0.0+build", "2.0.0-rc..2"]:
            with self.subTest(version=version), self.assertRaises(ValueError):
                self.load(**{SINK: version})
        with self.assertRaisesRegex(ValueError, "Unknown"):
            self.load(**{"M.Super.Other": "2.0.0"})
        with self.assertRaisesRegex(ValueError, "prerelease"):
            self.load(**{CORE: "2.0.0-alpha", SINK: "2.0.0"})

    def test_inherited_floor(self):
        (self.root / "Directory.Build.props").write_text(
            "<Project><PropertyGroup><MinVerMinimumMajorMinor>2.3</MinVerMinimumMajorMinor></PropertyGroup></Project>")
        path = self.project(CORE)
        path.write_text(path.read_text().replace("<MinVerMinimumMajorMinor>2.0</MinVerMinimumMajorMinor>", ""))
        with self.assertRaisesRegex(ValueError, "2.3.0"):
            self.load(**{CORE: "2.2.9"})
        self.load(**{CORE: "2.3.0-rc.1", SINK: "2.0.0-rc.1"})

    def test_regeneration_updates_all_three_static_lists(self):
        path = Path(".github/workflows/release.yml")
        copy = self.root / path
        copy.parent.mkdir()
        original = (manifest.ROOT / path).read_text(encoding="utf-8")
        copy.write_text(original, encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "--write"):
            manifest.sync(self.root, self.packages)
        self.assertEqual(original, copy.read_text(encoding="utf-8"))
        manifest.sync(self.root, self.packages, write=True)
        manifest.sync(self.root, self.packages)
        changed = copy.read_text(encoding="utf-8")
        self.assertIn(f"      - '{SINK}-v*'", changed)
        self.assertIn(f"          - {SINK}\n          - {CORE}\n          - train\n", changed)
        self.assertIn(r"packages='M\.Super\.Sample\.Activities|M\.Super\.Extensions'", changed)
        self.assertNotIn("M.Super.AppInsights.Activities-v*", changed)


if __name__ == "__main__":
    unittest.main()
