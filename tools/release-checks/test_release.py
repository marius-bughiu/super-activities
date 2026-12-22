"""Rehearse release selection, packaging order and the handoff to the publisher."""

from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import publish
import release


CORE = "M.Super.Extensions"
SINK = "M.Super.AppInsights.Activities"
OTHER = "M.Super.Activities"
PACKAGES = {SINK: [CORE], CORE: [], OTHER: []}
TRAIN = {SINK: "2.2.0", CORE: "2.1.3"}
TAG = CORE + "-v2.1.3"


class TrainTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.data = {"packages": PACKAGES, "train": TRAIN}
        self.git("init", "--quiet")
        self.git("commit", "--allow-empty", "-m", "stable")
        for package in PACKAGES:
            self.git("tag", package + "-v1.0.1")
        self.git("commit", "--allow-empty", "-m", "release")

    def git(self, *args):
        subprocess.run(["git", "-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                        "-c", "commit.gpgsign=false", "-c", "tag.gpgsign=false", *args],
                       cwd=self.root, check=True, stdout=subprocess.PIPE)

    def test_publishing_requires_all_reviewed_tags_at_the_same_commit(self):
        self.git("tag", "-a", TAG, "-m", "Extensions")
        self.git("tag", SINK + "-v2.2.0", "HEAD~")
        with self.assertRaisesRegex(ValueError, "must point at this commit"):
            release.selection(self.root, self.data, "train", "", True, TAG)
        self.git("tag", "-f", SINK + "-v2.2.0")
        self.assertEqual(TRAIN, release.selection(self.root, self.data, "train", "", True, TAG))

    def test_dispatch_requires_a_member_tag_and_push_cannot_publish_reserved_member(self):
        for ref in ("main", OTHER + "-v2.0.0", SINK + "-v2.2.1"):
            with self.assertRaisesRegex(ValueError, "exact tag"):
                release.selection(self.root, self.data, "train", "", True, ref)
        with self.assertRaisesRegex(ValueError, "Reserved"):
            release.selection(self.root, self.data, CORE, "2.1.3", True, TAG)
        self.git("tag", CORE + "-v2.1.4")
        self.assertEqual({CORE: "2.1.4"}, release.selection(
            self.root, self.data, CORE, "2.1.4", True, CORE + "-v2.1.4"))

    def test_automatic_preview_only_selects_changed_or_new_packages_and_cannot_publish(self):
        self.data["train"] = {}
        for package in PACKAGES:
            project = self.root / "src" / package.removeprefix("M.")
            history = project / "obj/package-history"
            history.mkdir(parents=True)
            (history / "baseline.txt").write_text("" if package == OTHER else "1.0.1")
            if package == SINK:
                (project / "Change.cs").write_text("// change")
                self.git("add", "src/Super.AppInsights.Activities/Change.cs")
                self.git("commit", "-m", "App Insights change")
        result = release.selection(self.root, self.data, "train", "", False, "main")
        self.assertEqual({SINK: "", OTHER: ""}, result)
        with self.assertRaisesRegex(ValueError, "exact tag"):
            release.selection(self.root, self.data, "train", "", True, TAG)

    def test_planned_dry_run_uses_requested_versions_without_tags(self):
        self.assertEqual(TRAIN, release.selection(self.root, self.data, "train", "", False, "main"))

    @patch("release.subprocess.check_output")
    def test_every_external_pin_checks_source_and_stable_consumers_reject_prereleases(self, pin):
        pin.return_value = "1.0.1"
        self.assertEqual({CORE: "1.0.1", OTHER: "3.0.0"},
                         release.pins_for([CORE, OTHER], "2.2.0", {OTHER: "3.0.0"}))
        pin.assert_called_once_with([*release.TOOLS, "pin", CORE + "-v", "2.2.0", "--check-source"], text=True)
        with self.assertRaisesRegex(ValueError, "Ineligible"):
            release.pins_for([CORE], "2.2.0", {CORE: "2.1.3-beta"})

    @patch("release.pack")
    def test_plan_passes_actual_versions_and_artifacts_in_dependency_order(self, pack):
        def fake_pack(package, version, pins, publish_mode, directory, commit):
            directory.mkdir()
            for extension in (".nupkg", ".snupkg"):
                (directory / (package + "." + version + extension)).write_bytes(b"test")
            return version

        pack.side_effect = fake_pack
        output = self.root / "out"
        release.build(PACKAGES, TRAIN, True, output, "commit")
        self.assertEqual([CORE, SINK], [c.args[0] for c in pack.call_args_list])
        self.assertEqual({CORE: "2.1.3"}, pack.call_args.args[2])
        self.assertEqual([{"id": CORE, "version": "2.1.3", "dependencies": {}},
                          {"id": SINK, "version": "2.2.0", "dependencies": {CORE: "2.1.3"}}],
                         publish.read_plan(output))
        with self.assertRaisesRegex(ValueError, "empty artifact directory"):
            release.build(PACKAGES, TRAIN, True, output, "commit")

    @patch("release.pack", side_effect=ValueError("Invalid symbols"))
    def test_failed_build_produces_no_publishable_plan(self, pack):
        output = self.root / "out"
        with self.assertRaisesRegex(ValueError, "Invalid symbols"):
            release.build(PACKAGES, TRAIN, True, output, "commit")
        self.assertFalse((output / "plan.json").exists())


if __name__ == "__main__":
    unittest.main()
