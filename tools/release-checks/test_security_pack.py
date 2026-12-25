"""Check the security review pack and prove that a gap stops the build."""

from pathlib import Path
import json
import os
import re
import subprocess
import tempfile
import unittest

from crypto import PAGE as INVENTORY
from security_pack import FILES, FOLDER, OVERVIEW, ROOT, SECTIONS, problems


PACKAGE = "M.Super.Probe.Activities"
PAGE = f"{FOLDER}/{PACKAGE}.md"
CODE = "src/Super.Probe.Activities/Probe.cs"
# Nothing builds or runs this project. It names 1.0.1 only because that version is on NuGet.org.
# Read docs/telemetry-remediation.md before you use 1.0.1 anywhere else.
PROJECT = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup>
  <ItemGroup><PackageReference Include="M.Super.Extensions" Version="[1.0.1]" /></ItemGroup>
</Project>
"""
# Reports and tools use these IDs, so an ID never changes its meaning. Give a new item the next free number.
HARDENING = {
    "SUPER-H001": "Run a supported Robot version",
    "SUPER-H002": "Run jobs without administrator rights",
    "SUPER-H003": "Protect the installation folder of the Robot",
    "SUPER-H004": "Protect the package folder",
    "SUPER-H005": "Protect project folders",
    "SUPER-H006": "Require signed packages",
    "SUPER-H007": "Name the signers that you trust",
    "SUPER-H008": "Install packages again after a change",
    "SUPER-H009": "Allow only approved package feeds",
    "SUPER-H010": "Protect Super's machine settings file",
    "SUPER-H011": "Control the environment variables",
    "SUPER-H012": "Stop the extra traffic of the Azure SDK",
    "SUPER-H013": "Protect the folders for reports and security events",
    "SUPER-H014": "Protect the profile of the Robot account",
    "SUPER-H015": "Allow only known outbound connections",
}


class PackTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.write(".github/release.json", json.dumps({"packages": {PACKAGE: []}}))
        self.write("src/Super.Probe.Activities/packages.lock.json",
                   json.dumps({"dependencies": {"net6.0": {"Some.Library": {"resolved": "1.2.3"}}}}))
        self.write(INVENTORY, "<!-- CRYPTO -->\n| Algorithm | Source |\n| --- | --- |\n"
                              f"| SHA-1 thumbprint | [Probe.cs](../../{CODE}) |\n<!-- /CRYPTO -->\n")
        self.write(CODE, "")
        self.write(FILES, "# Files\n")
        self.write(OVERVIEW, f"[Probe]({PACKAGE}.md)\n")
        self.page = "\n".join(f"## {section}\n\nNone.\n" for section in SECTIONS).replace(
            "## Cryptography\n\nNone.", "## Cryptography\n\nA SHA-1\nthumbprint finds a certificate.")
        self.write(PAGE, self.page)

    def write(self, path, text):
        (self.root / path).parent.mkdir(parents=True, exist_ok=True)
        (self.root / path).write_text(text, encoding="utf-8")

    def test_the_pack_covers_every_shipped_package(self):
        if errors := problems(ROOT):
            self.fail("\n\n".join(errors))

    def test_a_new_package_gets_an_outline_that_only_needs_answers(self):
        (self.root / PAGE).unlink()
        self.write(OVERVIEW, "")
        error, = problems(self.root)
        message, outline = error.split("\n\n", 1)
        self.assertIn(f"{PACKAGE} has no page", message)
        self.assertIn(f"Create {PAGE}", message)
        self.write(PAGE, outline)
        self.assertEqual(len(SECTIONS), len([e for e in problems(self.root) if "needs text under" in e]))
        self.write(PAGE, re.sub("^(## .+)$", r"\1\n\nSHA-1 thumbprint", outline, flags=re.M))
        self.write(OVERVIEW, f"[Probe]({PACKAGE}.md)\n")
        self.assertEqual([], problems(self.root))

    def test_every_section_and_the_link_from_the_overview_are_required(self):
        for section in SECTIONS:
            with self.subTest(section=section):
                self.write(PAGE, self.page.replace(f"## {section}\n", f"## Other {section}\n"))
                self.assertIn(f"needs text under '## {section}'", problems(self.root)[0])
        self.write(PAGE, self.page)
        self.write(OVERVIEW, f"Read {PACKAGE}.\n")
        self.assertIn(f"{OVERVIEW} does not link to {PACKAGE}.md", *problems(self.root))
        (self.root / OVERVIEW).unlink()
        self.assertIn(f"{OVERVIEW} does not link to {PACKAGE}.md", *problems(self.root))

    def test_a_page_of_a_removed_package_is_reported(self):
        self.write(f"{FOLDER}/M.Super.Gone.md", self.page)
        self.assertIn("M.Super.Gone.md belongs to no package", *problems(self.root))

    def test_names_in_the_code_need_a_mention(self):
        self.write(CODE, """
            // "SUPER_COMMENT", "comment.db" and "https://comment.example"
            const string Name = "SUPER_PROBE_TOKEN", Prefix = "super-probe-", Schema = "http://json-schema.org/draft";
            const string Secret = "AZURE_PROBE_SECRET", Store = "tokens.db", Extension = ".json", Field = "job.key";
            var uri = new Uri($"https://probe.example/{path}");
            var input = Path.Combine(folder, "settings.json");
            """)
        on_page = ("SUPER_PROBE_TOKEN", "AZURE_PROBE_SECRET", "probe.example", "settings.json", "super-probe-", "tokens.db")
        # A file that the package keeps also belongs in the inventory of local files.
        expected = [(PAGE, word) for word in on_page] + [(FILES, word) for word in on_page[-2:]]
        self.assertCountEqual([f"{page} does not mention {word}, which {CODE} uses." for page, word in expected],
                              problems(self.root))
        self.write(PAGE, self.page + "".join(f"`{word}`\n" for word in on_page))
        self.write(FILES, "`super-probe-*` and `tokens.db`\n")
        self.assertEqual([], problems(self.root))

    def test_shared_code_belongs_to_each_package_that_compiles_it(self):
        shared = "src/Shared/Beacon.cs"
        self.write(shared, 'var names = new[] { "SUPER_BEACON_TOKEN", "super-beacon-", "https://beacon.example/collect" };')
        self.write(INVENTORY, (self.root / INVENTORY).read_text(encoding="utf-8").replace(
            "<!-- /CRYPTO -->", f"| SHA-256 | [Beacon.cs](../../{shared}) |\n<!-- /CRYPTO -->"))
        self.assertEqual([], problems(self.root))
        self.write("src/Shared/Other/Other.cs", "")
        for include in ("../Shared/*.cs", "..\\Shared\\Beacon.cs", "../Shared/Other/*.cs;../Shared/*.cs",
                        "..\\Shared\\Beacon.cs;\n      ../Shared/Other/*.cs;"):
            with self.subTest(include=include):
                self.write("src/Super.Probe.Activities/Super.Probe.Activities.csproj",
                           f'<Project><ItemGroup><Compile Include="{include}" Link="Shared/%(Filename)" /></ItemGroup></Project>')
                self.assertCountEqual([
                    f"{PAGE} does not mention SUPER_BEACON_TOKEN, which {shared} uses.",
                    f"{PAGE} does not mention beacon.example, which {shared} uses.",
                    f"{PAGE} does not mention super-beacon-, which {shared} uses.",
                    f"{FILES} does not mention super-beacon-, which {shared} uses.",
                    f"{PAGE} does not mention SHA-256 under '## Cryptography'. {INVENTORY} lists it for {shared}.",
                ], problems(self.root))

    def test_a_new_library_version_or_algorithm_needs_a_review(self):
        self.write(PAGE, self.page + "It uses `Some.Library` 1.2.3.\n")
        self.assertEqual([], problems(self.root))
        self.write(PAGE, self.page + "It uses `Some.Library` 1.2.2.\n")
        self.assertIn("describes Some.Library 1.2.2, but src/Super.Probe.Activities restores another", *problems(self.root))
        self.write(PAGE, self.page + "It uses `Some.Library` 1.2.3-rc.1.\n")
        self.assertIn("describes Some.Library 1.2.3-rc.1, but src/Super.Probe.Activities restores another", *problems(self.root))
        lock = "src/Super.Probe.Activities/packages.lock.json"
        self.write(lock, (self.root / lock).read_text(encoding="utf-8").replace("1.2.3", "1.2.3-rc.1"))
        self.assertEqual([], problems(self.root))
        self.write(PAGE, self.page.replace("thumbprint", "value"))
        self.assertIn(f"does not mention SHA-1 thumbprint under '## Cryptography'. {INVENTORY} lists it for {CODE}",
                      *problems(self.root))

    def test_a_missing_file_or_renamed_test_is_reported(self):
        link = "[`Works`](../../tests/ProbeTests.cs)"
        self.write(PAGE, f"{self.page}{link}, [web](https://probe.example) and [above](#data)\n")
        self.assertIn("links to ../../tests/ProbeTests.cs, which does not exist", *problems(self.root))
        self.write("tests/ProbeTests.cs", "void Works() { }")
        self.assertEqual([], problems(self.root))
        self.write("tests/ProbeTests.cs", "void WorksWell() { }")
        self.assertIn("names Works, which is no longer in ../../tests/ProbeTests.cs", *problems(self.root))


class HardeningTests(unittest.TestCase):
    def setUp(self):
        self.page = (ROOT / FOLDER / "host-hardening.md").read_text(encoding="utf-8")
        self.config = (ROOT / FOLDER / "NuGet.example.config").read_text(encoding="utf-8")

    def test_each_item_keeps_its_id_and_has_the_same_parts(self):
        items = [item for item in re.split("^##+ ", self.page, flags=re.M) if item.startswith("SUPER-H")]
        sections = [match for item in items for match in re.findall(r"\A(SUPER-H\d+)\n\n\*\*(.+?)\.?\*\*", item)]
        table = [(name, title) for name, link, title in
                 re.findall(r"^\| \[(SUPER-H\d+)\]\(#(.+?)\) \| (.+?) \|", self.page, re.M) if link == name.lower()]
        # Two items with one ID also fail here, because the lists then have different lengths.
        self.assertEqual(sorted(HARDENING.items()), sorted(sections))
        self.assertEqual(sorted(HARDENING.items()), sorted(table))
        for item in items:
            with self.subTest(item=item[:10]):
                for part in ("Why", "Check", "Change"):
                    self.assertIn(f"\n- **{part}", item)

    def restore(self, config):
        """Restore a Super package into an empty folder and return the exit code and the output."""
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp).resolve()
            for name, text in (("NuGet.config", config), ("Probe.csproj", PROJECT)):
                (folder / name).write_text(text, encoding="utf-8")
            # The SDK checks signatures by default on Windows and Linux, but not on macOS.
            result = subprocess.run(
                ["dotnet", "restore", folder / "Probe.csproj", "--configfile", folder / "NuGet.config",
                 "--packages", folder / "packages"], cwd=ROOT,
                env={**os.environ, "DOTNET_NUGET_SIGNATURE_VERIFICATION": "true"},
                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, encoding="utf-8", timeout=300)
        if "NU1301" in result.stdout:
            self.skipTest("A package feed did not answer.")
        return result.returncode, result.stdout

    def test_example_config_uses_the_feeds_of_this_repository(self):
        # A wrong address looks like a feed that does not answer, and the test below then skips itself.
        self.assertEqual(*(dict(re.findall(r'<add key="([^"]+)" value="(https:[^"]+)"', text))
                           for text in ((ROOT / "nuget.config").read_text(encoding="utf-8"), self.config)))

    def test_example_config_needs_every_signer(self):
        code, output = self.restore(self.config)
        self.assertEqual(0, code, output)
        for signer, entries in ((r"nuget\.org", 1), (r"UiPath\w*", 2)):
            with self.subTest(missing=signer):
                config, count = re.subn(rf'<(author|repository) name="{signer}"[\s\S]*?</\1>', "", self.config)
                self.assertEqual(entries, count)
                code, output = self.restore(config)
                self.assertNotEqual(0, code)
                self.assertIn("NU3034", output)


if __name__ == "__main__":
    unittest.main()
