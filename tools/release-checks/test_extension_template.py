"""Generate and run the observer starter using only the locked repository cache."""

import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from xml.etree import ElementTree as ET


ROOT = Path(__file__).resolve().parents[2]
TEMPLATE = ROOT / "samples/extension/template"


class ExtensionTemplateTests(unittest.TestCase):
    def test_create_and_run_outside_the_checkout(self):
        cached = Path(os.environ.get("NUGET_PACKAGES", ROOT / ".nuget/packages")).resolve()
        self.assertTrue(cached.is_dir(), "Run the locked repository restore first.")
        host = shutil.which("dotnet")
        self.assertIsNotNone(host)
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            project = root / "generated projects" / "Contoso.Support.Observer"
            hive = root / "template hive"
            env = dict(os.environ, DOTNET_CLI_HOME=str(root / "home"), NUGET_PACKAGES=str(root / "packages"),
                       DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true", DOTNET_CLI_TELEMETRY_OPTOUT="1",
                       DOTNET_GENERATE_ASPNET_CERTIFICATE="false")

            def dotnet(*args, cwd=project, check=True):
                return subprocess.run([host, *args], cwd=cwd, env=env, check=check, timeout=180,
                                      capture_output=not check, text=True)

            project.parent.mkdir()
            dotnet("new", "install", TEMPLATE, "--debug:custom-hive", hive, cwd=root)
            dotnet("new", "super-extension", "-n", project.name, "--no-update-check",
                   "--debug:custom-hive", hive, cwd=project.parent)
            dotnet("new", "uninstall", TEMPLATE, "--debug:custom-hive", hive, cwd=root)
            for folder in ("src", "tests"):
                self.assertTrue((project / folder / "packages.lock.json").is_file())
            self.assertTrue((project / "src" / f"{project.name}.csproj").is_file())

            config = ET.Element("configuration")
            sources = ET.SubElement(config, "packageSources")
            ET.SubElement(sources, "clear")
            ET.SubElement(sources, "add", key="cached", value=str(cached))
            offline = root / "offline.config"
            ET.ElementTree(config).write(offline, encoding="utf-8")

            # Keep even the referenced runtime's build outputs outside the checkout.
            build = ["-m:1", "--disable-build-servers", f"-p:ArtifactsPath={root / 'out'}"]
            source = f"-p:SuperActivitiesRoot={ROOT}"
            dotnet("restore", "tests", "--locked-mode", "--configfile", offline, source, *build)
            for path in ("", root / "missing checkout"):
                result = dotnet("build", "src", "--no-restore", f"-p:SuperActivitiesRoot={path}", *build, check=False)
                self.assertNotEqual(result.returncode, 0)
                self.assertIn("Set -p:SuperActivitiesRoot", result.stdout + result.stderr)
            dotnet("build", "tests", "-c", "Release", "--no-restore", source, *build)
            dotnet("test", "tests", "-c", "Release", "--no-build", source, *build,
                   "-p:TestTfmsInParallel=false", "--", "RunConfiguration.TreatNoTestsAsError=true",
                   f"RunConfiguration.DotNetHostPath={host}")


if __name__ == "__main__":
    unittest.main()
