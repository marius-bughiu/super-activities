"""Exercise the local starter with packages from the existing locked restore."""

import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from xml.etree import ElementTree as ET
from zipfile import ZipFile


ROOT = Path(__file__).resolve().parents[2]
TEMPLATE = ROOT / "samples/activity-package/template"


def snapshot():
    return {f.relative_to(TEMPLATE): f.read_bytes() for f in TEMPLATE.rglob("*") if f.is_file()}


class ActivityTemplateTests(unittest.TestCase):
    def test_create_build_test_and_pack_outside_the_checkout(self):
        before = snapshot()
        cached = Path(os.environ.get("NUGET_PACKAGES", ROOT / ".nuget/packages")).resolve()
        self.assertTrue(cached.is_dir(), "Run the locked repository restore first.")
        host = shutil.which("dotnet")
        self.assertIsNotNone(host)
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            hive = root / "hive"
            project = root / "Acme.Activities"
            env = dict(os.environ, DOTNET_CLI_HOME=str(root / "home"), NUGET_PACKAGES=str(root / "packages"),
                       DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true", DOTNET_CLI_TELEMETRY_OPTOUT="1",
                       DOTNET_GENERATE_ASPNET_CERTIFICATE="false")

            def dotnet(*args, cwd=project):
                subprocess.run([host, *args], cwd=cwd, env=env, check=True, timeout=120)

            dotnet("new", "install", TEMPLATE, "--debug:custom-hive", hive, cwd=root)
            dotnet("new", "super-activity-package", "-n", project.name, "--no-update-check",
                   "--debug:custom-hive", hive, cwd=root)
            self.assertTrue((project / "AGENTS.md").is_file())
            for file in ("global.json", "nuget.config"):
                self.assertEqual((ROOT / file).read_text(), (project / file).read_text())
            for folder in ("src", "tests"):
                self.assertTrue((project / folder / "packages.lock.json").is_file())

            # Read the already restored archives as a local feed. All writes stay in temp.
            config = ET.Element("configuration")
            sources = ET.SubElement(config, "packageSources")
            ET.SubElement(sources, "clear")
            ET.SubElement(sources, "add", key="cached", value=str(cached))
            offline = root / "offline.config"
            ET.ElementTree(config).write(offline, encoding="utf-8")
            dotnet("restore", "--locked-mode", "--configfile", offline, "--disable-build-servers", "-m:1")
            dotnet("build", "-c", "Release", "--no-restore", "--disable-build-servers", "-m:1")
            dotnet("test", "-c", "Release", "--no-build", "--disable-build-servers", "-m:1", "--",
                   "RunConfiguration.TreatNoTestsAsError=true", f"RunConfiguration.DotNetHostPath={host}")
            dotnet("pack", "src", "-c", "Release", "--no-build", "-o", "artifacts")

            package = project / "artifacts" / "Acme.Activities.0.1.0-local.nupkg"
            with ZipFile(package) as archive:
                self.assertIn("README.md", archive.namelist())
                self.assertIn("content/docs/overview.md", archive.namelist())
                page = archive.read("content/docs/activities/FormatCaseReference.md").decode("utf-8")
                example = ET.fromstring(page.split("```xml")[1].split("```")[0].strip())
                self.assertEqual(example.tag, "{clr-namespace:Acme.Activities;assembly=Acme.Activities}FormatCaseReference")
                self.assertEqual(example.get("Number"), "42")
                self.assertEqual([n for n in archive.namelist() if n.endswith(".dll")],
                                 ["lib/net6.0/Acme.Activities.dll"])
                manifest = ET.fromstring(archive.read("Acme.Activities.nuspec"))
                self.assertEqual(manifest.findtext("./{*}metadata/{*}id"), project.name)
                self.assertEqual([(d.attrib["id"], d.attrib["version"]) for d in manifest.iterfind(".//{*}dependency")],
                                 [("System.Activities.ViewModels", "1.20251103.2")])
        self.assertEqual(snapshot(), before)


if __name__ == "__main__":
    unittest.main()
