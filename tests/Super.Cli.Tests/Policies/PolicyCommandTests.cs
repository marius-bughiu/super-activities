using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Corvus.Text.Json.RuntimeEvaluator;
using Super.Cli.Policies;
using Super.Shared;
using Xunit;

namespace Super.Cli.Tests.Policies;

public sealed class PolicyCommandTests : IDisposable
{
    private const string E = "Super.Extensions.";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("super-policy-cli-");
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly Dictionary<string, string> _environment = [];
    private readonly StringWriter _output = new(), _error = new();
    private static readonly string Sample = Path.Combine(AppContext.BaseDirectory, "policy.json");

    public void Dispose()
    {
        _key.Dispose();
        _root.Delete(recursive: true);
    }

    private string FilePath(string name) => Path.Combine(_root.FullName, name);

    private string Save(string name, string text)
    {
        File.WriteAllText(FilePath(name), text);
        return FilePath(name);
    }

    private static string Policy(string settings, string rest = "") => $$"""{"schemaVersion":1,"id":"central","version":3,"settings":{{settings}}{{rest}}}""";

    private int Run(params string[] args)
    {
        _output.GetStringBuilder().Clear();
        _error.GetStringBuilder().Clear();
        return PolicyCommand.Run(["policy", .. args], _output, _error, _environment.GetValueOrDefault);
    }

    private SuperPolicy Read(string file) => SuperPolicy.Parse(SignedDocument.Verify(File.ReadAllText(file), [SignedDocument.PinOf(_key)]).Payload);

    [Fact]
    public void SignsWithAKeyFromAFileOrAVariableAndPrintsItsPin()
    {
        string pem = _key.ExportPkcs8PrivateKeyPem(), signed = FilePath("a.jws"), pin = SignedDocument.PinOf(_key);
        Assert.Equal(0, Run("sign", Sample, "--key", Save("key.pem", pem), "--out", signed));
        Assert.Contains("Key pin " + pin, _output.ToString());
        Assert.Contains("SHA-256 " + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Sample))), _output.ToString());
        Assert.Equal("contoso-production", Read(signed).Stamp.Id);

        _environment["POLICY_KEY"] = _key.ExportEncryptedPkcs8PrivateKeyPem("synthetic", new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000));
        _environment["POLICY_PASSWORD"] = "synthetic";
        Assert.Equal(0, Run("sign", Sample, "--key-env", "POLICY_KEY", "--password-env", "POLICY_PASSWORD", "--out", FilePath("b.jws")));
        Assert.Equal(1, Read(FilePath("b.jws")).Stamp.Version);
        // The older PEM form of OpenSSL.
        Assert.Equal(0, Run("sign", Sample, "--key", Save("sec1.pem", _key.ExportECPrivateKeyPem()), "--out", FilePath("c.jws")));
        Assert.Equal(0, Run("lint", signed, "--keys", pin));
        Assert.Contains("which is pinned", _output.ToString());

        // Never replace an earlier policy, and never print a part of a key.
        string before = File.ReadAllText(signed);
        Assert.Equal(2, Run("sign", Sample, "--key", FilePath("key.pem"), "--out", signed));
        Assert.Equal(before, File.ReadAllText(signed));
        Assert.DoesNotContain(pem.Split('\n')[1], _output.ToString() + _error);
    }

    [Fact]
    public void ACompanyCertificateSignsInTwoStepsAndTheKeyStaysAway()
    {
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=Synthetic", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        string input = FilePath("input.txt"), signed = FilePath("signed.jws");
        Assert.Equal(0, Run("sign", Sample, "--public-key", Save("signer.pem", certificate.ExportCertificatePem()), "--signing-input", input));
        Assert.Contains("PS256", _output.ToString());
        File.WriteAllBytes(FilePath("signature.bin"), rsa.SignData(File.ReadAllBytes(input), HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
        Assert.Equal(0, Run("sign", "--signing-input", input, "--signature", FilePath("signature.bin"), "--out", signed));
        Assert.Equal(0, Run("lint", signed, "--keys", SignedDocument.PinOf(rsa)));
    }

    [Theory]
    [InlineData(DSASignatureFormat.Rfc3279DerSequence, false)]
    [InlineData(DSASignatureFormat.Rfc3279DerSequence, true)]
    [InlineData(DSASignatureFormat.IeeeP1363FixedFieldConcatenation, true)]
    public void AnEcSignatureCanHaveTheFormOfTheKeyService(DSASignatureFormat format, bool text)
    {
        string input = FilePath("input.txt"), signature = FilePath("signature");
        Assert.Equal(0, Run("sign", Sample, "--public-key", Save("public.pem", _key.ExportSubjectPublicKeyInfoPem()), "--signing-input", input));
        var bytes = _key.SignData(File.ReadAllBytes(input), HashAlgorithmName.SHA256, format);
        if (text) File.WriteAllText(signature, Convert.ToBase64String(bytes) + "\n");
        else File.WriteAllBytes(signature, bytes);
        Assert.Equal(0, Run("sign", "--signing-input", input, "--signature", signature, "--out", FilePath("out.jws")));
        Read(FilePath("out.jws"));

        bytes[^1] ^= 1;
        File.WriteAllBytes(signature, bytes);
        Assert.Equal(2, Run("sign", "--signing-input", input, "--signature", signature, "--out", FilePath("bad.jws")));
        Assert.False(File.Exists(FilePath("bad.jws")));
        Assert.Contains("signature does not match", _error.ToString());
    }

    [Fact]
    public void LintNamesEachProblemAndSignRefusesThem()
    {
        string file = Save("policy.json", Policy($$"""{"{{E}}Unknown":1,"{{E}}CaptureOutputArguments":true,"Super.Siem.Enabled":true}"""));
        Assert.Equal(1, Run("lint", file));
        Assert.Contains(E + "Unknown: This version of Super has no such policy setting.", _output.ToString());
        Assert.Contains(E + "CaptureOutputArguments: A policy can only set this to false.", _output.ToString());
        Assert.DoesNotContain("Siem", _output.ToString());
        Assert.Equal(1, Run("sign", file, "--key", Save("key.pem", _key.ExportPkcs8PrivateKeyPem()), "--out", FilePath("out.jws")));
        Assert.False(File.Exists(FilePath("out.jws")));
        // The two steps do not get around it.
        string input = Save("input.txt", PolicySigner.Prepare(File.ReadAllBytes(file), _key));
        File.WriteAllBytes(FilePath("signature"), _key.SignData(File.ReadAllBytes(input), HashAlgorithmName.SHA256));
        Assert.Equal(1, Run("sign", "--signing-input", input, "--signature", FilePath("signature"), "--out", FilePath("out.jws")));
        Assert.False(File.Exists(FilePath("out.jws")));

        Assert.Equal(1, Run("lint", Save("old.json", Policy("{}", ""","notAfter":"2020-01-01T00:00:00Z" """))));
        Assert.Contains("notAfter", _output.ToString());
        Assert.Equal(1, Run("lint", Save("both.json", Policy($$"""{"{{E}}RequiredExtensionTypes":["A"],"{{E}}ForbiddenExtensionTypes":["A"]}"""))));
        Assert.Equal(0, Run("lint", Sample));
    }

    [Fact]
    public void TestShowsWhatThePolicyMakesOfTheSettings()
    {
        string policy = Save("policy.json", Policy($$"""
            {"{{E}}CaptureOutputArguments":false,"{{E}}MaxValueLength":100,"{{E}}SensitiveNames":["Iban"],"Super.Siem.Enabled":true,
             "{{E}}ActivityRules":[{"type":"A","level":"Off"}]}
            """));
        Assert.Equal(1, Run("test", policy, Save("settings.json", $$"""{"{{E}}CaptureOutputArguments":true,"{{E}}MaxValueLength":50,"{{E}}SensitiveNames":["Card"]}""")));
        Assert.Equal(["Policy central version 3, SHA-256 " + SignedDocument.Hash(File.ReadAllBytes(policy)),
            E + "CaptureOutputArguments is overridden from true to false", E + "MaxValueLength stays 50",
            E + """SensitiveNames is extended from ["Card"] to ["Card","Iban"]""", "Super.Siem.Enabled becomes true",
            E + "ActivityRules limits each activity that one of its rules names"],
            _output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(0, Run("test", policy, Save("settings.json", "{}")));
        // The tool cannot know the value of an asset, so the result is incomplete.
        Assert.Equal(3, Run("test", policy, Save("settings.json", $$"""{"{{E}}MaxValueLength":"asset:Length"}""")));
        string full = JsonSerializer.Serialize(new { patterns = Enumerable.Range(0, 8).Select(number => "p" + number) });
        policy = Save("patterns.json", Policy($$$"""{"{{{E}}}RedactionPolicy":{"patterns":["extra"]}}"""));
        Assert.Equal(1, Run("test", policy, Save("settings.json", $$"""{"{{E}}RedactionPolicy":{{full}}}""")));
        Assert.Contains("more than eight patterns", _output.ToString());
        Assert.Equal(1, Run("test", policy, Save("settings.json", $$"""{"{{E}}RedactionPolicy":{"mode":"allow"} }""")));
        Assert.Contains("""stays {"mode":"allow"}. It is invalid""", _output.ToString());
        Assert.Equal(2, Run("test", policy, Save("settings.json", "[]")));
    }

    // The rule of the policy, that of the project, the exit code and what the line says.
    [Theory]
    [InlineData("""{"displayName":"*","level":"Errors"}""", """{"type":"A","level":"Span+Arguments","arguments":["Iban"]}""", 1, "overrides rule 1 ")]
    [InlineData("""{"displayName":"*","level":"Errors"}""", """{"type":"A","level":"Summary"}""", 0, "overrides no rule")]
    [InlineData("""{"displayName":"*","level":"Errors"}""", """{"type":"A","milestone":"m"}""", 0, "overrides no rule")]
    [InlineData("""{"displayName":"*","arguments":["Id"]}""", """{"type":"A","arguments":["Id"]}""", 0, "overrides no rule")]
    [InlineData("""{"displayName":"*","arguments":["Id"]}""", """{"type":"A","arguments":["Id","Iban"]}""", 1, "overrides rule 1 ")]
    [InlineData("""{"type":"B","level":"Off"}""", """{"type":"A","level":"Span"}""", 0, "overrides no rule")]
    [InlineData("""{"type":"B","level":"Off"}""", """{"displayName":"Pay*","level":"Span"}""", 3, "can override rule 1 ")]
    [InlineData("""{"displayName":"Pay*","level":"Off"}""", """{"displayName":"Pay invoice","level":"Span"}""", 1, "overrides rule 1 ")]
    [InlineData("""{"displayName":"Pay*","level":"Off"}""", """{"displayName":"*invoice","level":"Span"}""", 3, "can override rule 1 ")]
    [InlineData("""{"type":"A`1","level":"Off"}""", """{"type":"A`1[[B]]","level":"Span"}""", 3, "can override rule 1 ")]
    // The first rule that matches counts.
    [InlineData("""{"type":"A","level":"Span"},{"displayName":"*","level":"Off"}""", """{"type":"A","level":"Span"},{"type":"C","level":"Span"}""", 1, "overrides rule 2 ")]
    // An earlier rule can keep some activities at their level, so the later one is not certain.
    [InlineData("""{"type":"A","level":"Span"},{"displayName":"*","level":"Off"}""", """{"displayName":"*","level":"Span"}""", 3, "can override rule 1 ")]
    [InlineData("""{"type":"A","level":"Errors"},{"displayName":"*","level":"Off"}""", """{"displayName":"*","level":"Span"}""", 1, "overrides rule 1 ")]
    [InlineData("""{"type":"A","level":"Off"},{"displayName":"*","level":"Span"}""", """{"displayName":"*","level":"Span"}""", 3, "can override rule 1 ")]
    [InlineData("""{"type":"A","level":"Span"},{"displayName":"*","level":"Span"}""", """{"displayName":"*","level":"Span"}""", 0, "overrides no rule")]
    public void TestComparesTheActivityRules(string cap, string own, int code, string expected)
    {
        string policy = Save("policy.json", Policy($$"""{"{{E}}ActivityRules":[{{cap}}]}"""));
        Assert.Equal(code, Run("test", policy, Save("settings.json", $$"""{"{{E}}ActivityRules":[{{own}}]}""")));
        Assert.Contains($"{E}ActivityRules {expected}", _output.ToString());
    }

    [Fact]
    public void TestCoversWhatThePolicyChangesWithoutNamingIt()
    {
        string policy = Save("policy.json", Policy($$"""{"{{E}}CaptureLevelLimit":"Errors","{{E}}ForbiddenExtensionTypes":["A.B"],"{{E}}RequiredExtensionTypes":["C.D"]}"""));
        Assert.Equal(1, Run("test", policy, Save("settings.json", $$"""
            {"{{E}}CaptureLevel":"Span+Arguments","{{E}}AllowedExtensionTypes":"A.B","{{E}}ActivityRules":[{"type":"A","level":"Span"}]}
            """)));
        Assert.Contains(E + "CaptureLevel is overridden from Span+Arguments to Errors", _output.ToString());
        Assert.Contains(E + """AllowedExtensionTypes is overridden from A.B to ["C.D"]""", _output.ToString());
        Assert.Contains(E + "ActivityRules overrides rule 1 of the project", _output.ToString());
        // The same settings without a conflict.
        Assert.Equal(0, Run("test", policy, Save("settings.json", $$"""
            {"{{E}}CaptureLevel":"Summary","{{E}}AllowedExtensionTypes":"C.D","{{E}}ActivityRules":[{"type":"A","level":"Off"}]}
            """)));
        foreach (var key in new[] { "CaptureLevel", "AllowedExtensionTypes", "ActivityRules" })
            Assert.Equal(3, Run("test", policy, Save("settings.json", $$"""{"{{E}}{{key}}":"asset:Value"}""")));
        // A switch needs its extension, and the default of the volume policy applies to a rule without a level.
        policy = Save("policy.json", Policy($$"""{"Super.Siem.Enabled":true,"{{E}}ActivityRules":[{"displayName":"*","level":"Errors"}]}"""));
        Assert.Equal(1, Run("test", policy, Save("settings.json", $$"""{"{{E}}AllowedExtensionTypes":"A.B"}""")));
        Assert.Contains("Super.Siem.Activities.SecurityEventForwarder", _output.ToString());
        const string Milestone = """[{"type":"A","milestone":"m"}]""";
        Assert.Equal(1, Run("test", policy, Save("settings.json", $$"""{"{{E}}ActivityRules":{{Milestone}},"{{E}}VolumePolicy":{"defaultLevel":"Span"} }""")));
        Assert.Equal(3, Run("test", policy, Save("settings.json", $$"""{"{{E}}ActivityRules":{{Milestone}},"{{E}}VolumePolicy":"asset:Volume"}""")));
        Assert.Equal(1, Run("test", policy, Save("settings.json", $$"""{"{{E}}ActivityRules":"no JSON"}""")));
        Assert.Contains("cannot read the rules", _output.ToString());
    }

    [Fact]
    public void MistakesInTheInputNeverPrintItsContents()
    {
        Assert.Equal(0, Run("--help"));
        Assert.Equal(PolicyCommand.Usage + Environment.NewLine, _output.ToString());
        string[][] usage = [[], ["other"], ["lint"], ["lint", Sample, Sample], ["lint", Sample, "--out", "x"], ["test", Sample], ["sign", Sample],
            ["sign", Sample, "--out", "x"], ["sign", Sample, "--key", "k", "--key-env", "E", "--out", "x"], ["lint", Sample, "--keys"],
            ["sign", Sample, "--signing-input", "a", "--signature", "b", "--out", "c"], ["lint", Sample, "--keys", "a", "--keys", "b"]];
        Assert.All(usage, args =>
        {
            Assert.Equal(2, Run(args));
            Assert.Equal(PolicyCommand.Usage + Environment.NewLine, _error.ToString());
        });
        string secret = Save("secret.txt", "private-marker");
        string[][] wrong = [["lint", secret], ["lint", FilePath("missing-marker")], ["lint", Sample, "--keys", SignedDocument.PinOf(_key)],
            ["sign", Sample, "--key", secret, "--out", FilePath("x")], ["sign", Sample, "--key-env", "NOT_SET", "--out", FilePath("x")],
            ["sign", Sample, "--key", Save("public.pem", _key.ExportSubjectPublicKeyInfoPem()), "--out", FilePath("x")],
            ["sign", Sample, "--public-key", secret, "--signing-input", FilePath("x")]];
        Assert.All(wrong, args =>
        {
            Assert.Equal(2, Run(args));
            Assert.NotEmpty(_error.ToString());
            Assert.DoesNotContain("marker", _error.ToString() + _output);
            Assert.False(File.Exists(FilePath("x")));
        });
        Assert.Equal(2, Program.Run(["policy"], _output, _error));
    }

    private static string Example(PolicySetting setting) => setting.Merge switch
    {
        PolicyMerge.OnlyTrue => "true",
        PolicyMerge.OnlyFalse => "false",
        PolicyMerge.Lowest or PolicyMerge.Highest => "30",
        PolicyMerge.LowestLevel => "\"Span+Arguments\"",
        PolicyMerge.Redaction => """{"mode":"drop","allowListOnly":true,"patterns":["\\d{16}"],"properties":["OrderId"]}""",
        PolicyMerge.LowestBudget => """{"job":{"calls":20,"units":{"AIU":4.5}},"process":{"tokens":0,"cost":{"EUR":10}}}""",
        PolicyMerge.McpServers => """{"servers":[{"url":"https://a.example/mcp","tools":["*"]},{"command":"npx","arguments":["-y","a@1.0.0"],"variables":["KEY"],"tools":[]}]}""",
        PolicyMerge.ActivityRules => """[{"type":"A","level":"Off"},{"displayName":"B","idRef":"C","level":"Span+Arguments","arguments":["x"]},{"idRef":"C","arguments":[]}]""",
        _ => """["A.B`1[[System.String]]"]"""
    };

    /// <summary>The guide is what an operator follows, so its tables and examples must match the code.</summary>
    [Fact]
    public void TheGuideMatchesTheTableAndItsExamplesAreValid()
    {
        string guide = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "signed-policy.md")).ReplaceLineEndings("\n");
        string Rows(string from, string to) => guide[guide.IndexOf(from, StringComparison.Ordinal)..guide.IndexOf(to, StringComparison.Ordinal)];
        var table = Rows("### What a policy can set", "A setting that the policy does not name").Split('\n').Where(line => line.StartsWith('|')).Skip(2).ToArray();
        string[] Keys(string rule) => [.. Regex.Matches(Assert.Single(table, line => line.StartsWith("| " + rule)), "`(Super[^`]+)`").Select(match => match.Groups[1].Value).Order()];
        foreach (var kind in PolicySetting.All.GroupBy(setting => setting.Merge switch
                 {
                     PolicyMerge.OnlyTrue => "Only `true`", PolicyMerge.OnlyFalse => "Only `false`",
                     PolicyMerge.Lowest or PolicyMerge.LowestLevel => "The lower", PolicyMerge.Highest => "The higher",
                     PolicyMerge.Union => "Both lists", PolicyMerge.Intersection => "Only entries", _ => "[Own rule]"
                 })) Assert.Equal(kind.Select(setting => setting.Key).Order(), Keys(kind.Key));

        var examples = Regex.Matches(guide, "^ *```json\n(.+?)^ *```", RegexOptions.Multiline | RegexOptions.Singleline).Select(match => match.Groups[1].Value)
            .Where(text => !text.Contains("Super.Policy.")).ToArray();
        Assert.Equal(3, examples.Length);
        Assert.All(examples, text => Assert.Empty(SuperPolicy.Parse(Encoding.UTF8.GetBytes(text.Contains("schemaVersion") ? text : Policy(text))).Problems));
        // The largest policy that the guide promises still fits after signing.
        string padding = new('x', 190_000 - Policy("{}", ""","description":"" """).Length);
        Assert.Equal(0, Run("sign", Save("large.json", Policy("{}", $$""","description":"{{padding}}" """)), "--key", Save("large.pem", _key.ExportPkcs8PrivateKeyPem()), "--out", FilePath("large.jws")));
    }

    [Fact]
    public void TestShowsTheEffectOnBudgetsAndServers()
    {
        string policy = Save("policy.json", Policy("""{"Super.Governance.AiBudgetLimit":{"job":{"calls":5}},"Super.Mcp.AllowedServers":{"servers":[]}}"""));
        Assert.Equal(1, Run("test", policy, Save("settings.json", """{"Super.Governance.AiBudget":{"job":{"calls":9}}}""")));
        Assert.Contains("""Super.Governance.AiBudget is overridden from {"job":{"calls":9}} to {"job":{"calls":5}}""", _output.ToString());
        Assert.Contains("Super.Mcp.AllowedServers has no value, and the policy adds none", _output.ToString());
        Assert.Equal(0, Run("test", policy, Save("settings.json", """{"Super.Governance.AiBudget":{"job":{"calls":4}}}""")));
        Assert.Equal(3, Run("test", policy, Save("settings.json", """{"Super.Governance.AiBudget":"asset:Budget"}""")));
        Assert.Equal(1, Run("test", policy, Save("settings.json", """{"Super.Mcp.AllowedServers":{"servers":[{"command":"npx"}]}}""")));
    }

    [Fact]
    public void AnotherCurveIsRefusedWithAdvice()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.Equal(2, Run("sign", Sample, "--key", Save("p384.pem", other.ExportECPrivateKeyPem()), "--out", FilePath("p384.jws")));
        Assert.Contains("Use a P-256 key", _error.ToString());
        Assert.False(File.Exists(FilePath("p384.jws")));
    }

    [Fact]
    public void ThePublishedSchemaAndTheParserAgree()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "super-policy.schema.json");
        using var schema = JsonSchemaEvaluator.Compile(File.ReadAllBytes(file), new JsonSchemaEvaluatorOptions { DefaultDialect = JsonSchemaDialect.Draft202012 });
        using var published = JsonDocument.Parse(File.ReadAllText(file));
        var settings = published.RootElement.GetProperty("properties").GetProperty("settings").GetProperty("properties");
        Assert.Equal(PolicySetting.All.Select(setting => setting.Key), settings.EnumerateObject().Select(setting => setting.Name));
        Assert.All(settings.EnumerateObject(), setting => Assert.NotEmpty(setting.Value.GetProperty("description").GetString()!));
        Agree(File.ReadAllText(Sample), true);
        string[] values = ["true", "false", "0", "1", "3650", "3651", "1000001", "1.5", "null", "\"Off\"", "\"Inherit\"", "\"\"", "{}", "[]", "[1]", "[\"\"]",
            "[\" A\"]", "[\"A\",\"A\"]", "[\"A\",\"B C\"]", """{"mode":"mask"}""", """{"allowListOnly":false}""", """{"patterns":[]}""", """{"properties":[]}""",
            """{"patterns":["1","2","3","4","5","6","7","8","9"]}""", """{"id":"a"}""", """[{"type":"A"}]""", """[{"level":"Off"}]""", """[{"type":" ","level":"Off"}]""",
            """[{"type":"A","level":"Inherit"}]""", """[{"type":"A","level":"Span+Arguments"}]""", """[{"type":"A","level":"Span+Arguments","arguments":[]}]""",
            """[{"type":"A","level":"Span","arguments":["x"]}]""", """[{"type":"A","level":"Span","arguments":[]}]""", """[{"type":"A","level":"Off","milestone":"m"}]""",
            """{"job":{}}""", """{"job":{},"process":{"calls":0}}""", """{"job":{"calls":-1}}""", """{"job":{"units":{}}}""", """{"job":{"units":{"A B":1}}}""", """{"day":{"calls":1}}""",
            """{"servers":[]}""", """{"servers":[{}]}""", """{"servers":[{"url":"shop"}]}""", """{"servers":[{"url":"https://a.example"}]}""", """{"servers":[{"command":""}]}""",
            """{"servers":[{"url":"https://a.example","command":"npx"}]}""", """{"servers":[{"url":"https://a.example","command":"npx","arguments":["-y"]}]}""",
            """{"servers":[{"url":"https://a.example","command":"npx","variables":["A"]}]}""", """{"servers":[{"url":"https://a.example","variables":["A"]}]}""",
            """{"servers":[{"url":"https://a.example","arguments":[]}]}""", """{"servers":[{"command":"npx","tools":"x"}]}""", """{"servers":[{"command":"npx","tools":[null]}]}""",
            """{"servers":[{"command":"npx","tool":["x"]}]}"""];
        foreach (var setting in PolicySetting.All)
        {
            Agree(Policy($$$"""{"{{{setting.Key}}}":{{{Example(setting)}}}}"""), true);
            foreach (var value in values) Agree(Policy($$$"""{"{{{setting.Key}}}":{{{value}}}}"""));
        }
        foreach (var text in new[] { "{}", "[]", Policy("[]"), Policy("""{"Super.Unknown":1}"""), Policy("{}", ""","extra":1"""),
                     Policy("{}", ""","notAfter":"2027-01-01" """), Policy("{}").Replace("\"version\":3", "\"version\":0"),
                     Policy("{}").Replace("\"version\":3", "\"version\":9007199254740992"), Policy("{}").Replace("central", "1a"),
                     Policy("{}").Replace("\"schemaVersion\":1", "\"schemaVersion\":2") }) Agree(text, false);
        Agree(Policy("{}", ""","notAfter":"2027-01-01T00:00:00.5Z","description":"x","$schema":"y" """), true);

        void Agree(string text, bool? expected = null)
        {
            bool parsed;
            try { parsed = SuperPolicy.Parse(Encoding.UTF8.GetBytes(text)).Problems.Count == 0; }
            catch (PolicyException) { parsed = false; }
            Assert.True(parsed == (expected ?? parsed), text);
            Assert.True(parsed == schema.Evaluate(text), $"The parser says {parsed} about {text}");
        }
    }
}
