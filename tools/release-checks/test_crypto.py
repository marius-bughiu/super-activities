"""Check the cryptography inventory and prove that weak algorithms stop the build."""

from pathlib import Path
import re
import subprocess
import tempfile
import unittest

from crypto import EXCEPTION, PAGE, ROOT, SCRIPT, problems


HEADER = "| Algorithm | Key size | Source |\n| --- | --- | --- |\n"
CODE = "src/Super.Probe/Probe.cs"


class InventoryTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def check(self, code, *rows, file=CODE, header=HEADER):
        for path, text in ((file, code), (PAGE, f"<!-- CRYPTO -->\n{header}{''.join(rows)}<!-- /CRYPTO -->\n")):
            (self.root / path).parent.mkdir(parents=True, exist_ok=True)
            (self.root / path).write_text(text, encoding="utf-8")
        return problems(self.root)

    @staticmethod
    def row(algorithm, key="256 bits", file=CODE):
        return f"| {algorithm} | {key} | [Source](../../{file}) |\n"

    def test_the_page_lists_the_algorithms_in_shipped_code(self):
        if errors := problems(ROOT):
            self.fail("\n\n".join(errors))

    def test_a_missing_row_is_printed_for_the_real_table(self):
        header = (ROOT / PAGE).read_text(encoding="utf-8").split("<!-- CRYPTO -->\n")[1].splitlines(True)[:2]
        code = "var tag = HMACSHA256.HashData(key, data);"
        error, = self.check(code, header="".join(header))
        self.assertIn(f"no complete row for HMAC-SHA-256 in {CODE}", error)
        row = error.splitlines()[-1] + "\n"
        self.assertIn("incomplete row", self.check(code, row, header="".join(header))[0])
        self.assertEqual([], self.check(code, row.replace("?", "Known"), header="".join(header)))

    def test_each_algorithm_in_a_file_needs_a_row(self):
        error, = self.check("RandomNumberGenerator.Fill(nonce); new ChaCha20Poly1305(key);", self.row("Random numbers"))
        self.assertIn(f"no complete row for ChaCha20-Poly1305 in {CODE}", error)

    def test_a_stale_row_is_reported(self):
        rows = self.row("SHA-256"), self.row("RSA")
        error, = self.check("SHA256.HashData(data);", *rows)
        self.assertIn(f"lists RSA in {CODE}", error)
        error, = self.check("SHA256.HashData(data);", self.row("SHA-256"), self.row("SHA-256", file="src/Gone.cs"))
        self.assertIn("lists SHA-256 in src/Gone.cs", error)

    def test_every_cell_and_the_source_link_are_required(self):
        for row in (self.row("SHA-256", key=" "), self.row("SHA-256", key="?"), "| SHA-256 | None | Probe.cs |\n",
                    self.row("SHA-256").replace(" | [", " | extra | [")):
            with self.subTest(row=row):
                self.assertIn("incomplete row", self.check("SHA256.HashData(data);", row)[0])

    def test_an_unknown_primitive_needs_a_name(self):
        error, = self.check("using System.Security.Cryptography;\nCngKey.Open(name);")
        self.assertIn(f"{CODE} uses cryptography that {SCRIPT} does not know", error)
        self.assertEqual([], self.check(
            "using System.Security.Cryptography;\ntry { } catch (CryptographicException) { }"))

    def test_only_code_counts(self):
        self.assertEqual([], self.check('''
            // SHA256.HashData(data)
            /* MD5.HashData(data)
               RSA.Create() */
            var plain = "a \\" SHA256";
            var path = @"C:\\"; var quoted = @"a "" SHA256";
            var quote = '"'; var next = "SHA256";
            var raw = """
                "SHA256"
                """;
            '''))
        for code in ('$"{Hex(SHA256.HashData(data))}"', '$$"""\n{{Hex(SHA256.HashData(data))}}\n"""',
                     '"//"; SHA256.HashData(data);', "'\"'; SHA256.HashData(data); // \""):
            with self.subTest(code=code):
                error, = self.check(f"var text = {code}")
                self.assertIn("no complete row for SHA-256", error)

    def test_weak_algorithms_are_rejected_with_or_without_a_row(self):
        for name, code in (("DES", "DES.Create()"), ("MD5", "IncrementalHash.CreateHash(HashAlgorithmName.MD5)"),
                           ("MD5", "new HMACMD5(key)"), ("RC2", "RC2.Create()"), ("SHA-1", "SHA1.HashData(data)"),
                           ("SHA-1", "rsa.SignData(data, HashAlgorithmName.SHA1, padding)"),
                           ("SHA-1", "RSAEncryptionPadding.OaepSHA1"), ("TripleDES", "TripleDES.Create()"),
                           ("an unnamed algorithm", 'HashAlgorithm.Create("MD5")'),
                           ("an unnamed algorithm", 'CryptoConfig.CreateFromName("MD5")'),
                           ("an unnamed algorithm", 'new HashAlgorithmName("MD5")'),
                           ("an unnamed algorithm", "new Rfc2898DeriveBytes(password, salt)")):
            for rows in ([], [self.row(name)]):
                with self.subTest(code=code, rows=rows):
                    self.assertIn(f"{CODE} uses {name}. The rules in {PAGE} forbid it",
                                  self.check(f"var weak = {code};", *rows)[0])

    def test_sha1_is_allowed_only_in_the_spdx_file(self):
        file, name = EXCEPTION
        self.assertEqual([], self.check("SHA1.HashData(data);", self.row(name, file=file), file=file))
        error, = self.check("SHA1.HashData(data); MD5.HashData(data);", self.row(name, file=file), file=file)
        self.assertIn(f"{file} uses MD5", error)


class BuildTests(unittest.TestCase):
    RULES = {"DES": "CA5351", "MD5": "CA5351", "RC2": "CA5351", "SHA1": "CA5350", "TripleDES": "CA5350"}
    # Compile every shipped project with one extra file. Take its references from the Release
    # build and keep the results beside these files, outside the source tree.
    FILES = {
        "Weak.cs": """using System.Security.Cryptography;
internal static class Weak
{
    internal static readonly object[] All =
        { DES.Create(), MD5.Create(), RC2.Create(), SHA1.Create(), TripleDES.Create() };
}
""",
        "weak.targets": """<Project>
  <ItemGroup><Compile Include="$(MSBuildThisFileDirectory)Weak.cs" /></ItemGroup>
</Project>
""",
        "weak.proj": """<Project>
  <PropertyGroup>
    <Common>Configuration=Release;BuildProjectReferences=false;ProduceReferenceAssembly=false</Common>
  </PropertyGroup>
  <ItemGroup>
    <Shipped Include="$(ShippedSource)/*/*.csproj"
             AdditionalProperties="IntermediateOutputPath=$(MSBuildThisFileDirectory)%(Filename)/" />
  </ItemGroup>
  <Target Name="Build">
    <MSBuild Projects="@(Shipped)" Targets="Compile" BuildInParallel="true" ContinueOnError="true"
             Properties="$(Common);CustomAfterMicrosoftCommonTargets=$(MSBuildThisFileDirectory)weak.targets" />
  </Target>
</Project>
""",
    }

    def test_weak_algorithms_stop_the_build_of_every_shipped_project(self):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp).resolve()
            for name, text in self.FILES.items():
                (folder / name).write_text(text, encoding="utf-8")
            result = subprocess.run(["dotnet", "msbuild", str(folder / "weak.proj"), "-nologo", "-m",
                                     f"-p:ShippedSource={ROOT / 'src'}"], cwd=ROOT, stdout=subprocess.PIPE,
                                    stderr=subprocess.STDOUT, text=True, encoding="utf-8")
        self.assertNotEqual(0, result.returncode, result.stdout)
        found = re.findall(r"error (\w+): .* algorithm (\w+) .*[\\/](\S+)\.csproj\]", result.stdout)
        projects = [path.stem for path in (ROOT / "src").glob("*/*.csproj")]
        self.assertEqual({(rule, name, project) for name, rule in self.RULES.items() for project in projects},
                         set(found), result.stdout)


if __name__ == "__main__":
    unittest.main()
