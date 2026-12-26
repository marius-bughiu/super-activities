"""Rehearse release selection, packaging order and the handoff to the publisher."""

from pathlib import Path
import re
import subprocess
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

import publish
import release


API = "M.Super.Extensions.Abstractions"
CORE = "M.Super.Extensions"
SINK = "M.Super.AppInsights.Activities"
OTHER = "M.Super.Activities"
CLI = "M.Super.Cli"
PORTABLE = "M.Super.Extensions.Core"
PACKAGES = {SINK: [CORE], CORE: [API], API: [], OTHER: [], CLI: []}
TRAIN = {SINK: "2.2.0", CORE: "2.1.3", API: "1.1.0"}
TAG = CORE + "-v2.1.3"


class BundledToolTests(unittest.TestCase):
    @patch("release.pack")
    def test_planned_versions_reach_bundled_dlls_without_creating_tool_pins(self, pack):
        packages = {SINK: [CORE], CORE: [API, PORTABLE], PORTABLE: [API], API: [], CLI: []}
        versions = {**TRAIN, PORTABLE: "1.3.0", CLI: "1.4.0"}

        def fake_pack(name, version, pins, publish_mode, directory, commit, folder):
            directory.mkdir()
            self.assertEqual({dep: versions[dep] for dep in packages[name]}, pins)
            if name == CLI:
                for dep in (PORTABLE, API):
                    self.assertEqual(versions[dep], (folder / f"{dep}.txt").read_text())
            deps = "".join(f'<dependency id="{dep}" version="{pin}"/>' for dep, pin in pins.items())
            with ZipFile(directory / f"{name}.{version}.nupkg", "w") as archive:
                archive.writestr(name + ".nuspec", f"""<package xmlns="urn:test"><metadata>
                    <id>{name}</id><version>{version}</version><dependencies>{deps}</dependencies>
                    </metadata></package>""")
            return version

        pack.side_effect = fake_pack
        with tempfile.TemporaryDirectory() as temp:
            release.build(packages, versions, False, Path(temp), "commit")
        self.assertEqual(len(packages), pack.call_count)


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
        self.git("tag", API + "-v1.1.0")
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

    def test_each_bundled_project_changes_the_cli_preview_since_its_own_previous_tag(self):
        self.git("tag", PORTABLE + "-v1.0.1")
        packages = {API: [], PORTABLE: [API], CLI: []}
        for package in packages:
            history = self.root / "src" / package.removeprefix("M.") / "obj/package-history"
            history.mkdir(parents=True)
            (history / "baseline.txt").write_text("1.0.1")
        for index, package in enumerate([API, PORTABLE], start=2):
            change = Path("src", package.removeprefix("M."), "Change.cs")
            (self.root / change).write_text("// change")
            self.git("add", change)
            self.git("commit", "-m", "Update " + package)
            self.assertIn(CLI, release.preview(self.root, packages))
            self.git("tag", CLI + f"-v1.0.{index}")
            (self.root / "src/Super.Cli/obj/package-history/baseline.txt").write_text(f"1.0.{index}")
            self.assertNotIn(CLI, release.preview(self.root, packages))

    def test_preview_includes_both_projects_compiling_the_changed_source_but_tool_can_release_alone(self):
        for package in PACKAGES:
            history = self.root / "src" / package.removeprefix("M.") / "obj/package-history"
            history.mkdir(parents=True)
            (history / "baseline.txt").write_text("1.0.1")
        shared = self.root / "src/Shared/Workflow.cs"
        shared.parent.mkdir()
        shared.write_text("// change")
        self.git("add", "src/Shared/Workflow.cs")
        self.git("commit", "-m", "Shared workflow change")
        self.assertEqual({CLI: "", CORE: ""}, release.preview(self.root, PACKAGES))
        self.git("tag", CLI + "-v1.0.2")
        self.assertEqual({CLI: "1.0.2"}, release.selection(
            self.root, self.data, CLI, "1.0.2", True, CLI + "-v1.0.2"))

    def test_shared_analyzer_policy_and_secret_sources_preview_only_the_packages_that_compile_them(self):
        packages = {**PACKAGES, release.GOVERNANCE: []}
        self.git("tag", release.GOVERNANCE + "-v1.0.1")
        for package in packages:
            history = self.root / "src" / package.removeprefix("M.") / "obj/package-history"
            history.mkdir(parents=True)
        for file, expected in (("Analyzer/AnalyzerModels.cs", {CORE, release.GOVERNANCE}),
                               ("Policy/SignedDocument.cs", {CORE, CLI}),
                               ("Secrets/SecretScanner.cs", {release.GOVERNANCE, CLI}),
                               ("Secrets/SecretFormats.cs", {release.GOVERNANCE, API, CLI})):
            with self.subTest(file=file):
                for package in packages:
                    self.git("tag", "--force", package + "-v1.0.1")
                    (self.root / "src" / package.removeprefix("M.") /
                        "obj/package-history/baseline.txt").write_text("1.0.1")
                shared = Path("src/Shared", file)
                (self.root / shared.parent).mkdir(parents=True, exist_ok=True)
                (self.root / shared).write_text("// change")
                self.git("add", shared)
                self.git("commit", "-m", "Change " + file)
                self.assertEqual(expected, set(release.preview(self.root, packages)))

    def test_shared_redaction_changes_preview_only_the_packages_that_compile_them(self):
        protection = "M.Super.DataProtection.Activities"
        self.git("tag", protection + "-v1.0.1")
        packages = {**PACKAGES, protection: []}
        for package in packages:
            history = self.root / "src" / package.removeprefix("M.") / "obj/package-history"
            history.mkdir(parents=True)
            (history / "baseline.txt").write_text("1.0.1")
        folder = Path("src/Shared/Redaction")
        (self.root / folder).mkdir(parents=True)
        for file, expected in (("Pseudonym.cs", {CORE, protection}), ("RedactedText.cs", {CORE, protection, CLI})):
            with self.subTest(file=file):
                for package in packages:
                    self.git("tag", "--force", package + "-v1.0.1")
                (self.root / folder / file).write_text("// change")
                self.git("add", folder / file)
                self.git("commit", "-m", "Change " + file)
                self.assertEqual(expected, set(release.preview(self.root, packages)))

    def test_shared_folders_preview_only_the_packages_that_compile_them(self):
        guardrails, coordination, messaging, kafka = (
            f"M.Super.{name}.Activities" for name in ("Guardrails", "Coordination", "Messaging", "Messaging.Kafka"))
        packages = {**PACKAGES, guardrails: [CORE], coordination: [], messaging: [], kafka: [messaging]}
        for package in packages:
            if package not in PACKAGES:
                self.git("tag", package + "-v1.0.1")
            history = self.root / "src" / package.removeprefix("M.") / "obj/package-history"
            history.mkdir(parents=True)
            (history / "baseline.txt").write_text("1.0.1")

        def change(folder, name):
            path = Path("src/Shared", folder, name)
            (self.root / path).parent.mkdir(parents=True, exist_ok=True)
            (self.root / path).write_text("// change")
            self.git("add", path)
            self.git("commit", "-m", f"Change {folder}/{name}")

        for folder in ("Guardrails", "Scopes"):
            change(folder, "README.md")
        with self.assertRaisesRegex(ValueError, "No packages changed"):
            release.preview(self.root, packages)
        change("Guardrails", "PromptScreening.cs")
        self.assertEqual(dict.fromkeys((guardrails, CLI), ""), release.preview(self.root, packages))
        change("Scopes", "SuspendGuard.cs")
        self.assertEqual(dict.fromkeys((guardrails, CLI, coordination, messaging), ""), release.preview(self.root, packages))

    def test_every_package_with_business_exceptions_previews_their_shared_source(self):
        others = [package for package in release.BUSINESS if package not in PACKAGES]
        for package in others:
            self.git("tag", package + "-v1.0.1")
        packages = {**PACKAGES, **{package: [] for package in others}}
        for package in packages:
            history = self.root / "src" / package.removeprefix("M.") / "obj/package-history"
            history.mkdir(parents=True)
            (history / "baseline.txt").write_text("1.0.1")
        shared = Path("src/Shared/Business/BusinessFailure.cs")
        (self.root / shared.parent).mkdir(parents=True)
        (self.root / shared).write_text("// change")
        self.git("add", shared)
        self.git("commit", "-m", "Shared business exception change")
        self.assertEqual({package: "" for package in release.BUSINESS}, release.preview(self.root, packages))
        # The list must match the projects.
        links = {"M." + project.stem for project in (release.ROOT / "src").glob("*/*.csproj")
                 if "Shared/Business/" in project.read_text(encoding="utf-8")}
        self.assertEqual(set(release.BUSINESS), links)

    def test_the_aws_signature_previews_http_but_the_rest_of_its_folder_does_not(self):
        self.assertIn("src/Shared/Cloud/AwsSignature.cs", release.source_paths(release.HTTP))
        self.assertNotIn(":(glob)src/Shared/Cloud/*.cs", release.source_paths(release.HTTP))
        self.assertIn(":(glob)src/Shared/Cloud/*.cs", release.source_paths(release.AUDIT))

    def test_each_linked_source_file_previews_its_package(self):
        for project in (release.ROOT / "src").glob("*/*.csproj"):
            paths = release.source_paths("M." + project.stem)
            for source in re.findall(r'\.\./(Shared/[^;"]+)', project.read_text(encoding="utf-8")):
                with self.subTest(project=project.stem, source=source):
                    self.assertTrue({f"src/{source}", f":(glob)src/{source.rpartition('/')[0]}/*.cs"} & set(paths))

    def test_linked_folders_preview_every_package_that_compiles_them(self):
        packages = {**PACKAGES, **{package: [] for users in release.SHARED.values() for package in users}}
        for package in packages:
            history = self.root / "src" / package.removeprefix("M.") / "obj/package-history"
            history.mkdir(parents=True)
            (history / "baseline.txt").write_text("1.0.1")
        for folder, expected in release.SHARED.items():
            with self.subTest(folder=folder):
                for package in packages:
                    self.git("tag", "--force", package + "-v1.0.1")
                shared = Path("src/Shared", folder, "Code.cs")
                (self.root / shared.parent).mkdir(parents=True)
                (self.root / shared).write_text("// change")
                self.git("add", shared)
                self.git("commit", "-m", "Change " + folder)
                self.assertEqual(set(expected), set(release.preview(self.root, packages)))
                # The list above must match the projects.
                links = {"M." + project.stem for project in (release.ROOT / "src").glob("*/*.csproj")
                         if f"Shared/{folder}/*.cs" in project.read_text(encoding="utf-8").replace("\\", "/")}
                self.assertEqual(set(expected), links)

    @staticmethod
    def parent(path, child, pin):
        version = path.name.removeprefix(CORE + ".").removesuffix(".nupkg")
        with ZipFile(path, "w") as archive:
            archive.writestr(CORE + ".nuspec", f"""<package xmlns="urn:test"><metadata>
                <id>{CORE}</id><version>{version}</version><dependencies><group targetFramework="net6.0">
                <dependency id="{child}" version="{pin}"/><dependency id="SomeRuntime" version="1.0.0"/>
                </group></dependencies></metadata></package>""")

    @patch("release.verify.download")
    def test_train_stages_exact_parent_for_sbom_and_pins_transitive_build(self, download):
        folder = self.root / "stage"
        folder.mkdir()
        (self.root / CORE).mkdir()
        for version, pin in [("2.1.3", "1.1.0"), ("2.1.3-rc.2", "1.1.0-rc.1")]:
            with self.subTest(version=version):
                parent = self.root / CORE / f"{CORE}.{version}.nupkg"
                self.parent(parent, API, pin)
                direct = {CORE: version}
                resolved = release.stage_siblings(PACKAGES, direct, self.root, folder)
                self.assertEqual({CORE: version, API: pin}, resolved)
                self.assertEqual({CORE: version}, direct)
                self.assertEqual(parent.read_bytes(), (folder / parent.name).read_bytes())
        download.assert_not_called()

    @patch("release.git")
    @patch("release.subprocess.run")
    @patch("release.verify.download")
    def test_external_parent_is_verified_and_its_exact_child_source_checked(self, download, run, git):
        archive = self.root / f"{CORE}.2.1.3.nupkg"
        download.side_effect = lambda name, version, path: self.parent(path, API, "1.0.1")
        tag = f"{API}-v1.0.1"
        git.side_effect = [tag, ""]
        pins = release.stage_siblings(PACKAGES, {CORE: "2.1.3"}, self.root, self.root)
        self.assertEqual("1.0.1", pins[API])
        download.assert_called_once_with(CORE, "2.1.3", archive)
        run.assert_called_once_with(["dotnet", "nuget", "verify", "--all", archive], check=True)
        self.assertEqual((release.ROOT, "tag", "--merged=HEAD", "--list", tag), git.call_args_list[0].args)
        git.assert_called_with(release.ROOT, "diff", "--name-only", f"refs/tags/{tag}", "HEAD",
                               "--", "src/Super.Extensions.Abstractions", "src/Shared/Secrets/SecretFormats.cs")
        git.side_effect = [""]
        with self.assertRaisesRegex(ValueError, "release history"):
            release.stage_siblings(PACKAGES, {CORE: "2.1.3"}, self.root, self.root)
        git.side_effect = [tag, "src/Super.Extensions.Abstractions/ISink.cs"]
        with self.assertRaisesRegex(ValueError, "changed since"):
            release.stage_siblings(PACKAGES, {CORE: "2.1.3"}, self.root, self.root)

    def test_staged_parent_needs_expected_siblings_and_eligible_pins(self):
        (self.root / CORE).mkdir()
        for child, pin in [(OTHER, "1.0.0"), (API, "1.0"), (API, "1.2.0-rc.1"), (API, "1.2.0")]:
            self.parent(self.root / CORE / f"{CORE}.2.1.3.nupkg", child, pin)
            with self.subTest(child=child, pin=pin), self.assertRaises(ValueError):
                release.stage_siblings(PACKAGES, {CORE: "2.1.3", API: "1.0.1"}, self.root, self.root)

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
        def fake_pack(package, version, pins, publish_mode, directory, commit, folder):
            directory.mkdir()
            for extension in (".nupkg", ".snupkg"):
                (directory / (package + "." + version + extension)).write_bytes(b"test")
            if package == CORE:
                self.parent(directory / f"{package}.{version}.nupkg", API, pins[API])
            if package == SINK:
                self.assertEqual(TRAIN[API], (folder / f"{API}.txt").read_text())
                self.assertEqual(TRAIN[CORE], (folder / f"{CORE}.txt").read_text())
            return version

        pack.side_effect = fake_pack
        output = self.root / "out"
        release.build(PACKAGES, TRAIN, True, output, "commit")
        self.assertEqual([API, CORE, SINK], [c.args[0] for c in pack.call_args_list])
        self.assertEqual({API: "1.1.0"}, pack.call_args_list[1].args[2])
        self.assertEqual({CORE: "2.1.3"}, pack.call_args.args[2])
        self.assertEqual([{"id": API, "version": "1.1.0", "dependencies": {}},
                          {"id": CORE, "version": "2.1.3", "dependencies": {API: "1.1.0"}},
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
