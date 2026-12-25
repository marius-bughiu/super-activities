"""Check the cryptography inventory and prove that weak algorithms stop the build."""

from pathlib import Path
import re
import subprocess
import tempfile
import unittest

from crypto import ALGORITHMS, EXCEPTIONS, PAGE, ROOT, contains, problems


HEADER = "| Algorithm | Key size | Source |\n| --- | --- | --- |\n"
CODE = "src/Super.Probe/Probe.cs"


class InventoryTests(unittest.TestCase):
    # These .NET types only carry data, or need a name in ALGORITHMS to do cryptography.
    INERT = (r"AsnEncodedData\w*|Asymmetric\w+|Authenticat\w+|CipherMode|Crypto(?:Config|Stream\w*)"
             r"|Cryptographic\w+|DeriveBytes|EC(?:Algorithm|Curve\w*|KeyXmlFormat|Parameters|Point)"
             r"|ExtendedProtectionPolicy|(?:From|To)Base64\w+|HMAC|(?:Keyed)?HashAlgorithm(?:Name)?|I?Csp\w+"
             r"|ICryptoTransform|IncrementalHash|InvalidCredentialException|Key(?:Number|Sizes)|MaskGenerationMethod"
             r"|NamedCurves|Oid\w*|OpenFlags|PaddingMode|Pbe\w+|Pem(?:Encoding|Fields)|PolicyEnforcement"
             r"|Protection(?:Level|Scenario)|PublicKey|Safe\w+Handle|ServiceNameCollection|SignatureDescription"
             r"|Store(?:Location|Name)|SubjectAlternativeNameBuilder|SymmetricAlgorithm|X500\w+|X509Certificate\w*"
             r"|X509\w*Extension\w*|X509(?:ContentType|FindType|IncludeOption|KeyUsageFlags|NameType|Revocation\w+)"
             r"|X509(?:Store|VerificationFlags)")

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

    def test_every_net_cryptography_type_is_known(self):
        # The SDK documents every public type of the runtime in XML files.
        result = subprocess.run(["dotnet", "msbuild", "tools/ReleaseTools/ReleaseTools.csproj",
                                 "-getProperty:NetCoreTargetingPackRoot"],
                                cwd=ROOT, check=True, stdout=subprocess.PIPE, text=True, encoding="utf-8")
        packs = Path(result.stdout.strip())
        docs = "".join(path.read_text(encoding="utf-8")
                       for name in ("System.Net.Quic", "System.Net.Security", "System.Security.Cryptography")
                       for path in packs.glob(f"Microsoft.NETCore.App.Ref/*/ref/net10.0/{name}.xml"))
        types = re.findall(r'<member name="T:[\w.]+\.(\w+)"', docs)
        self.assertGreater(len(types), 200, f"The .NET 10 reference documentation is missing in {packs}.")
        known = "|".join([*ALGORITHMS.values(), self.INERT])
        self.assertEqual([], [name for name in types if not contains(known, name)],
                         "Add these .NET types to ALGORITHMS in crypto.py or to INERT in this file.")

    def test_names_count_beside_other_cryptography(self):
        other = ("var certificate = new X509Certificate2(File.ReadAllBytes(path)); try { SHA256.HashData(data);"
                 " CryptographicOperations.ZeroMemory(key); } catch (CryptographicException) { }")
        self.assertEqual([], self.check(other, self.row("SHA-256")))
        for name, code in (("CNG key", "CngKey.Create(CngAlgorithm.Rsa);"),
                           ("PEM private key", "X509Certificate2.CreateFromPemFile(path);"),
                           ("PKCS#12", "var opened = new X509Certificate2(Path.Combine(folder, name), password);"),
                           ("PKCS#12", "certificates.Import(path, password);"),
                           ("SCRAM", "config.SaslMechanism = SaslMechanism.ScramSha512;"),
                           ("TLS", "config.SecurityProtocol = SecurityProtocol.SaslSsl;"),
                           ("TLS", "config.SecurityProtocol = SecurityProtocol.Ssl;"),
                           ("X.509", "certificate.Verify();"),
                           ("XML signature or encryption", "new SignedXml(document).ComputeSignature();")):
            with self.subTest(code=code):
                error, = self.check(f"{other} {code}", self.row("SHA-256"))
                self.assertIn(f"no complete row for {name} in {CODE}", error)

    def test_a_constructor_call_can_leave_out_its_type(self):
        for code in ("private static readonly HttpClient Client = new();", "HttpClient Client { get; } = new(handler);",
                     "HttpClient Create(HttpMessageHandler handler) => new(handler);",
                     "HttpClient? client; void Open() { client ??= new(); }",
                     "HttpClient?client;void Open(){client??=new();}", "HttpClient\n client\n =\n new ( handler );",
                     "void Use(Api client) { } void Open() { HttpClient client = new(); }",
                     "var client = new System.Net.Http.HttpClient();"):
            with self.subTest(code=code):
                error, = self.check(code)
                self.assertIn(f"no complete row for TLS in {CODE}", error)
        self.assertEqual([], self.check("HttpClient client; Options options = new();"))

    def test_cryptography_from_outside_net_needs_a_decision(self):
        for name, code in (("Microsoft.IdentityModel", "using Microsoft.IdentityModel.Tokens;"),
                           ("Org.BouncyCastle", "using Org.BouncyCastle.Crypto;"),
                           ("NSec.Cryptography", "using NSec.Cryptography;"),
                           ("BCryptHashData", "static extern int BCryptHashData(nint hash);")):
            with self.subTest(code=code):
                error, = self.check(f"using System.Security.Cryptography; {code} SHA256.HashData(data);",
                                    self.row("SHA-256"))
                self.assertIn(f"{CODE} uses {name}. Cryptography from outside .NET needs a decision record", error)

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
            var name = $"{key}"; var last = "SHA256"; // SHA256
            #region The "MD5
            StringBuilder label = new("MD5"); StringBuilder other = new ("SHA1");
            var note = $"MD5 is off: {name}"; var escaped = $"{{MD5}} {name}";
            var raw1 = $"""MD5 is "off": {name}"""; var raw2 = $$"""{MD5} {{{name}}} {{new { A = 1 }}} SHA1""";
            var format = $"{date:MD5} {(on ? "MD5" : "SHA1")}"; var verbatim = @"""MD5"" \";
            var nested = $@"""DES"" {Say("MD5")} {name:X2}
                SHA1"; var end = $"{Say($"MD5 {name}")}";
            '''))
        for code in ('$"MD5 {Hex(SHA256.HashData(data))}"', '$$"""\n{{Hex(SHA256.HashData(data))}}\n"""',
                     '$"{{MD5}} {Say($"DES {Hex(SHA256.HashData(data))}")}"',
                     '$"""MD5 {Say("}", new { A = Hex(SHA256.HashData(data)) })} "DES" """',
                     '"//"; SHA256.HashData(data);', "'\"'; SHA256.HashData(data); // \"",
                     '$@"client {id}\nend"; SHA256.HashData(data); var tail = "x";',
                     '@$"""{id}""\n"; SHA256.HashData(data); var tail = "x";',
                     '$"{(last ? "}" : "{")}"; SHA256.HashData(data); // "',
                     '$"{new { A = new { B = "x" } }\n}"; SHA256.HashData(data); var tail = "x";'):
            with self.subTest(code=code):
                error, = self.check(f"var text = {code}")
                self.assertIn("no complete row for SHA-256", error)

    def test_weak_algorithms_are_rejected_with_or_without_a_row(self):
        for name, code in (("DES", "DES.Create()"), ("MD5", "IncrementalHash.CreateHash(HashAlgorithmName.MD5)"),
                           ("MD5", "new HMACMD5(key)"), ("RC2", "RC2.Create()"), ("SHA-1", "SHA1.HashData(data)"),
                           ("MD5", 'IncrementalHash.CreateHash(new("MD5"))'),
                           ("MD5", 'IncrementalHash.CreateHash(new ("MD5"))'),
                           ("MD5", 'IncrementalHash.CreateHash(new(\n    "MD5"\n))'),
                           ("MD5", 'IncrementalHash.CreateHash(new(name: "MD5"))'),
                           ("MD5", 'IncrementalHash.CreateHash( new ( name : "MD5" ) )'),
                           ("MD5", 'IncrementalHash.CreateHash(new(name:"MD5"))'),
                           ("an unnamed algorithm", 'HashAlgorithmName n = new("MD5"); IncrementalHash.CreateHash(n)'),
                           ("SHA-1", "rsa.SignData(data, HashAlgorithmName.SHA1, padding)"),
                           ("SHA-1", "RSAEncryptionPadding.OaepSHA1"), ("SHA-1", "CngKey.Create(CngAlgorithm.Sha1)"),
                           ("SHA-1", "xml.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA1Url"),
                           ("TripleDES", "TripleDES.Create()"),
                           ("TripleDES", "PbeEncryptionAlgorithm.TripleDes3KeyPkcs12"),
                           ("an unnamed algorithm", 'HashAlgorithm.Create("MD5")'),
                           ("an unnamed algorithm", 'CryptoConfig.CreateFromName("MD5")'),
                           ("an unnamed algorithm", 'new HashAlgorithmName("MD5")'),
                           ("an unnamed algorithm", "HashAlgorithmName n = new(name)"),
                           ("an unnamed algorithm", 'HashAlgorithmName.FromOid("1.3.14.3.2.26")'),
                           ("an unnamed algorithm", "certificate.Export(X509ContentType.Pfx, password)"),
                           ("an unnamed algorithm", "certificate.Export(contentType: X509ContentType.Pkcs12)"),
                           ("an unnamed algorithm", "certificate.Export(contentType:X509ContentType.Pfx,password:key)"),
                           ("an unnamed algorithm", "certificate\n.Export (\n contentType : X509ContentType . Pfx)"),
                           ("an unnamed algorithm",
                            "certificate.Export(password: Read(path), contentType: X509ContentType.Pfx)"),
                           ("an unnamed algorithm", "new Rfc2898DeriveBytes(password, salt)")):
            for rows in ([], [self.row(name)]):
                with self.subTest(code=code, rows=rows):
                    self.assertIn(f"{CODE} uses {name}. The rules in {PAGE} forbid it",
                                  self.check(f"{code};", *rows)[0])

    def test_sha1_is_allowed_only_in_two_files(self):
        self.assertEqual({"src/Super.Cli/Sbom/SpdxSha1.cs", "src/Super.SecOps.Activities/Stix/StixSha1.cs"},
                         {file for file, _ in EXCEPTIONS})
        rows = [self.row(name, file=file) for file, name in sorted(EXCEPTIONS)]
        for file, _ in EXCEPTIONS:
            self.check("SHA1.HashData(data);", *rows, file=file)
        self.assertEqual([], problems(self.root))
        for file, _ in sorted(EXCEPTIONS):
            with self.subTest(file):
                error, = self.check("SHA1.HashData(data); MD5.HashData(data);", *rows, file=file)
                self.assertIn(f"{file} uses MD5", error)
                self.check("SHA1.HashData(data);", *rows, file=file)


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
