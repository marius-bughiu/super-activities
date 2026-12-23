"""Exercise release history with actual local Git tags and unrelated package commits."""

from pathlib import Path
import subprocess
import tempfile
import unittest
from zipfile import ZipFile

from package_history import REPO, baseline, check, prepare


class PackedHistoryTests(unittest.TestCase):
    def test_tool_xml_and_generated_notes_are_checked_at_the_installed_paths(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            history = root / "src/Super.Cli/obj/package-history"
            history.mkdir(parents=True)
            notes = "# M.Super.Cli"
            (history / "CHANGELOG.md").write_text(notes)
            archive = root / "M.Super.Cli.1.0.0.nupkg"

            def verify(wrong=None):
                with ZipFile(archive, "w") as package:
                    package.writestr("M.Super.Cli.nuspec", f"""<package xmlns="urn:test"><metadata>
                        <id>M.Super.Cli</id><authors>Marius Bughiu</authors><copyright>Example</copyright>
                        <projectUrl>{REPO}</projectUrl><repository type="git" url="{REPO}" commit="abc" />
                        <releaseNotes>{notes}</releaseNotes></metadata></package>""")
                    for assembly in ["Super.Cli", "Super.Extensions.Abstractions", "Super.Extensions.Core"]:
                        name = "Wrong.Assembly" if assembly == wrong else assembly
                        package.writestr(f"tools/net10.0/any/{assembly}.xml",
                                         f"<doc><assembly><name>{name}</name></assembly></doc>")
                    package.writestr("CHANGELOG.md", notes)
                return check(archive, root, "abc")

            self.assertEqual(notes, verify())
            for wrong in ["Super.Cli", "Super.Extensions.Abstractions", "Super.Extensions.Core"]:
                with self.subTest(wrong=wrong), self.assertRaisesRegex(ValueError, "Wrong XML"):
                    verify(wrong)


class PackageHistoryTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.project = self.root / "src/Super.Sample"
        self.project.mkdir(parents=True)
        self.prefix = "M.Super.Sample-v"
        (self.project / "Super.Sample.csproj").write_text("""
            <Project><PropertyGroup>
              <PackageId>M.Super.Sample</PackageId>
              <MinVerTagPrefix>M.Super.Sample-v</MinVerTagPrefix>
              <MinVerMinimumMajorMinor>2.0</MinVerMinimumMajorMinor>
            </PropertyGroup></Project>""")
        (self.project / "CHANGELOG.md").write_text("# M.Super.Sample\n\nMigration guidance.\n")
        self.git("init", "--quiet")
        self.commit("First release", self.project)

    def git(self, *args):
        subprocess.run(["git", "-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                        "-c", "commit.gpgsign=false", "-c", "tag.gpgsign=false", *args],
                       cwd=self.root, check=True, stdout=subprocess.PIPE)

    def commit(self, title, folder):
        (folder / "Change.cs").write_text(title)
        self.git("add", ".")
        self.git("commit", "-m", title)

    def test_previous_stable_tag_and_project_only_notes(self):
        for version in ("1.9.9", "1.10.0", "1.11.0-rc.3", "01.20.0"):
            self.git("tag", self.prefix + version)
        self.git("tag", "M.Super.Other-v9.0.0")
        self.commit("Unrelated fix", self.root)
        self.commit("New behavior", self.project)
        current = self.prefix + "2.0.0"
        self.git("tag", current)
        prepare(self.project, current)
        history = self.project / "obj/package-history"
        self.assertEqual("1.10.0", (history / "baseline.txt").read_text())
        notes = (history / "CHANGELOG.md").read_text()
        self.assertIn("Migration guidance.", notes)
        self.assertIn("New behavior", notes)
        self.assertNotIn("Unrelated fix", notes)
        self.assertNotIn("First release", notes)

    def test_unreachable_release_is_excluded(self):
        self.git("checkout", "-q", "--detach")
        self.commit("Another lineage", self.project)
        self.git("tag", self.prefix + "9.0.0")
        self.git("checkout", "-q", "HEAD~")
        self.assertEqual("", baseline(self.project, self.prefix, ""))

    def test_sibling_release_on_same_commit_is_not_a_downloadable_baseline(self):
        self.git("tag", self.prefix + "1.0.1")
        self.commit("Prepare both packages", self.project)
        self.git("tag", "-a", self.prefix + "2.0.0", "-m", "New version")
        sibling = "M.Super.Other-v2.0.0"
        self.git("tag", sibling)
        prepare(self.project, sibling)
        self.assertEqual("1.0.1", (self.project / "obj/package-history/baseline.txt").read_text())

    def test_known_baseline_cannot_silently_disappear(self):
        path = self.project / "Super.Sample.csproj"
        path.write_text(path.read_text().replace("</PropertyGroup>",
                        "<PackageValidationBaselineVersion>1.0.1</PackageValidationBaselineVersion></PropertyGroup>"))
        with self.assertRaisesRegex(ValueError, "Missing reachable"):
            prepare(self.project, "")

    def test_rejects_tag_below_major_release_floor(self):
        with self.assertRaisesRegex(ValueError, "2.0.0"):
            prepare(self.project, self.prefix + "1.0.2")


if __name__ == "__main__":
    unittest.main()
