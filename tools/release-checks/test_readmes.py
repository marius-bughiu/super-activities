"""Verify the README checks against synthetic NuGet archives."""

import runpy
import tempfile
import unittest
from pathlib import Path
from zipfile import ZipFile


checker = runpy.run_path(str(Path(__file__).with_name("check-readmes.py")))
check = checker["check"]
support = checker["SUPPORT"]
logo = f'![Super]({checker["RAW"]}assets/super-activities.png)'


class PackageReadmeTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        (self.root / "assets").mkdir()
        (self.root / "assets/super-activities.png").write_bytes(b"logo")

    def verify(self, package_id="M.Super.Extensions", *, image=logo, title=None, links=support, notes=None,
               packed=None, icon=b"logo", readme="README.md", sample=""):
        package = self.root / f"{package_id}.1.0.0.nupkg"
        project = self.root / "src" / package_id.removeprefix("M.")
        project.mkdir(parents=True, exist_ok=True)
        source = project / "README.md"
        body = " ".join(f"[Link]({url})" for url in links)
        source.write_text(f"{image}\n\n# {title or package_id}\n\n{body}\n{sample}", encoding="utf-8")
        notes = " ".join(f"[Link]({url})" for url in support) if notes is None else notes
        with ZipFile(package, "w") as archive:
            archive.writestr(f"{package_id}.nuspec", f"""
                <package xmlns="urn:test"><metadata><id>{package_id}</id>
                <icon>super-activities.png</icon><readme>{readme}</readme>
                <releaseNotes>{notes}</releaseNotes></metadata></package>""")
            archive.writestr("super-activities.png", icon)
            archive.writestr("README.md", source.read_bytes() if packed is None else packed)
        check(package, self.root)

    def test_package_specific_readmes_and_release_link_formats(self):
        self.verify()
        self.verify("M.Super.AppInsights.Activities", notes="\n".join(support))
        self.verify("M.Super.Audit.Activities", notes="\n".join(support))
        self.verify("M.Super.Guardrails.Activities", notes="\n".join(support))
        self.verify("M.Super.Config.Activities", notes="\n".join(support))
        self.verify("M.Super.Diagnostics.Activities", notes="\n".join(support))
        self.verify("M.Super.Http.Activities", notes="\n".join(support))
        self.verify("M.Super.OpenTelemetry.Activities", notes="\n".join(support))
        self.verify("M.Super.Siem.Activities", notes="\n".join(support))
        self.verify("M.Super.Activities", links=(), notes="")
        self.verify("M.Super.Json.Activities", links=(), notes="")
        self.verify("M.Super.Calendar.Activities", links=(), notes="")
        self.verify("M.Super.Coordination.Activities", links=(), notes="")
        self.verify("M.Super.Governance.Activities", links=(), notes="")
        self.verify("M.Super.Extensions.Core", links=(), notes="")
        self.verify("M.Super.Cli", links=(), notes="")

    def test_swapping_packages_or_using_repository_readme_fails(self):
        for package_id in ("M.Super.Extensions", "M.Super.AppInsights.Activities", "M.Super.Activities",
                           "M.Super.Json.Activities", "M.Super.Audit.Activities", "M.Super.Calendar.Activities",
                           "M.Super.Guardrails.Activities", "M.Super.Config.Activities",
                           "M.Super.Coordination.Activities", "M.Super.Diagnostics.Activities",
                           "M.Super.Governance.Activities", "M.Super.Http.Activities",
                           "M.Super.OpenTelemetry.Activities", "M.Super.Siem.Activities", "M.Super.Cli"):
            with self.subTest(package_id=package_id), self.assertRaisesRegex(SystemExit, "own README"):
                self.verify(package_id, packed=f"{logo}\n\n# Super Activities for UiPath\n")

    def test_copied_source_with_wrong_package_title_fails(self):
        with self.assertRaisesRegex(SystemExit, "package title"):
            self.verify(title="M.Super.AppInsights.Activities")

    def test_manifest_and_packed_icon_must_match(self):
        with self.assertRaisesRegex(SystemExit, "matching its manifest"):
            self.verify(readme="guide.md")
        with self.assertRaisesRegex(SystemExit, "icon differs"):
            self.verify(icon=b"other")

    def test_gallery_logo_requires_absolute_markdown_image(self):
        for image in ("![Super](assets/super-activities.png)", '<img src="logo.png">', f"```\n{logo}\n```",
                      logo.replace("raw.githubusercontent.com", "example.org"), logo.replace("[Super]", "[]")):
            with self.subTest(image=image), self.assertRaisesRegex(SystemExit, "Markdown logo"):
                self.verify(image=image)

    def test_relative_documentation_links_fail(self):
        self.verify(sample="```csharp\nactions[0]();\n```\n")
        with self.assertRaisesRegex(SystemExit, "relative"):
            self.verify(links=(*support, "../../docs/robot-compatibility.md"))

    def test_support_urls_required_in_telemetry_packages(self):
        for package_id in ("M.Super.Extensions", "M.Super.AppInsights.Activities", "M.Super.Audit.Activities",
                           "M.Super.Guardrails.Activities", "M.Super.Config.Activities", "M.Super.Diagnostics.Activities",
                           "M.Super.Http.Activities", "M.Super.OpenTelemetry.Activities", "M.Super.Siem.Activities"):
            for url in support:
                with self.subTest(package_id=package_id, url=url):
                    with self.assertRaisesRegex(SystemExit, "README must link"):
                        self.verify(package_id, links=[url])
                    with self.assertRaisesRegex(SystemExit, "release notes must link"):
                        self.verify(package_id, notes=url)
        with self.assertRaisesRegex(SystemExit, "README must link"):
            self.verify(links=support[:1], sample=f"```markdown\n[Example]({support[1]})\n```\n")


if __name__ == "__main__":
    unittest.main()
