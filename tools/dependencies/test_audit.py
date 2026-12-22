"""Exercise the real locked restore against a synthetic transitive advisory on loopback."""

from functools import partial
from http.server import HTTPServer, SimpleHTTPRequestHandler
import json
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from threading import Thread
import unittest
from zipfile import ZipFile


AUDIT = Path(__file__).resolve().with_name("audit.sh")


class FixtureHandler(SimpleHTTPRequestHandler):
    def log_message(self, *args):
        pass


def package(folder, name, dependency=""):
    with ZipFile(folder / f"{name}.1.0.0.nupkg", "w") as archive:
        archive.writestr(f"{name}.nuspec", f"""<package><metadata>
            <id>{name}</id><version>1.0.0</version><authors>Test</authors>
            <description>Local test fixture</description>
            <dependencies>{dependency}</dependencies>
        </metadata></package>""")


def fixture(root, url, severity):
    package(root, "Test.Parent", '<dependency id="Test.Leaf" version="1.0.0"/>')
    package(root, "Test.Leaf")
    (root / "Example.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
        <PropertyGroup>
          <TargetFramework>net10.0</TargetFramework>
          <NuGetAudit>false</NuGetAudit>
          <NuGetAuditMode>direct</NuGetAuditMode>
        </PropertyGroup>
        <ItemGroup><PackageReference Include="Test.Parent" Version="1.0.0"/></ItemGroup>
    </Project>""")
    (root / "nuget.config").write_text(f"""<configuration>
        <packageSources><clear/><add key="local" value="."/></packageSources>
        <auditSources><clear/>
          <add key="fixture" value="{url}/index.json" allowInsecureConnections="true"/>
        </auditSources>
    </configuration>""")
    # https://learn.microsoft.com/nuget/api/vulnerability-info
    (root / "index.json").write_text(json.dumps({
        "version": "3.0.0",
        "resources": [{"@type": "VulnerabilityInfo/6.7.0", "@id": url + "/info.json"}],
    }))
    (root / "info.json").write_text(json.dumps([
        {"@id": url + "/page.json", "@name": "test", "@updated": "2026-01-01T00:00:00Z"},
    ]))
    (root / "page.json").write_text(json.dumps({
        "test.leaf": [{"severity": severity, "versions": "[1.0.0]", "url": "https://example.invalid/advisory"}],
    }))


def restore(root, *command):
    env = dict(
        os.environ,
        NUGET_PACKAGES=str(root / "packages"),
        NUGET_HTTP_CACHE_PATH=str(root / "cache"),
        DOTNET_CLI_UI_LANGUAGE="en-US",
        DOTNET_CLI_TELEMETRY_OPTOUT="1",
        DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true",
    )
    return subprocess.run(command, cwd=root, env=env, text=True, timeout=60,
                          stdout=subprocess.PIPE, stderr=subprocess.STDOUT)


class AuditTests(unittest.TestCase):
    def test_locked_transitive_advisory(self):
        diagnostics = ("warning NU1901", "warning NU1902", "error NU1903", "error NU1904")
        for severity, diagnostic in enumerate(diagnostics):
            with self.subTest(diagnostic=diagnostic), TemporaryDirectory() as directory:
                root = Path(directory)
                handler = partial(FixtureHandler, directory=directory)
                with HTTPServer(("127.0.0.1", 0), handler) as server:
                    fixture(root, f"http://127.0.0.1:{server.server_port}", severity)
                    initial = restore(root, "dotnet", "restore", "--use-lock-file", "--configfile", "nuget.config")
                    self.assertEqual(0, initial.returncode, initial.stdout)
                    worker = Thread(target=server.serve_forever)
                    worker.start()
                    try:
                        result = restore(root, "bash", str(AUDIT))
                    finally:
                        server.shutdown()
                        worker.join()
                self.assertIn(diagnostic, result.stdout)
                self.assertIn("Test.Leaf", result.stdout)
                self.assertEqual(severity < 2, result.returncode == 0, result.stdout)
