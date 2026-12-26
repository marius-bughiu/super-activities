using System.Security;
using Super.Extensions;
using Super.Shared;
using Xunit;

namespace Super.Audit.Activities.Tests;

#pragma warning disable SUPEREXP001 // Supply assets as a Robot host can.
public sealed class AuditTrailSettingsTests : IDisposable
{
    private const string VaultKey = "https://sample.vault.azure.net/keys/audit/0123456789abcdef0123456789abcdef";
    private const string KmsKey = "arn:aws:kms:eu-central-1:111122223333:key/1234abcd-12ab-34cd-56ef-1234567890ab";
    private readonly DirectoryInfo _root = TrailJob.TemporaryFolder();
    private readonly Dictionary<string, string> _machine;
    private readonly Dictionary<string, string> _environment = [];
    private readonly Dictionary<string, string> _project = [];

    public AuditTrailSettingsTests() => _machine = new(StringComparer.OrdinalIgnoreCase)
    {
        [AuditTrailSettings.Prefix + "Enabled"] = "true", [AuditTrailSettings.Prefix + "Directory"] = _root.FullName,
        [AuditTrailSettings.Prefix + "Signer"] = "KeyVault", [AuditTrailSettings.Prefix + "Key"] = VaultKey
    };

    public void Dispose() => _root.Delete(recursive: true);

    private string? this[string name] { set => _machine[AuditTrailSettings.Prefix + name] = value!; }

    private RunConfiguration Configuration(Dictionary<string, SecureString>? credentials = null) => new(new StubSettings(_project),
        credentials: credentials, provider: new Assets(), environment: name => _environment.GetValueOrDefault(name), machine: () => _machine);

    private AuditTrailSettings Read() => AuditTrailSettings.Read(Configuration());

    [Fact]
    public void AVaultKeyAndTheDefaultsAreEnough()
    {
        var settings = Read();
        Assert.True(settings.Enabled);
        Assert.IsType<KeyVaultSigner>(settings.Signer);
        Assert.Equal((200, 60, 5, false), (settings.CheckpointRecords, settings.CheckpointAge.TotalSeconds, settings.Flush.TotalSeconds, settings.CaptureInputs));
        Assert.IsType<FolderStore>(Assert.Single(settings.Stores));
        Assert.Null(settings.Timestamps);
    }

    [Fact]
    public void KmsAndBothCloudStoresCanBeCombined()
    {
        this["Signer"] = "Kms";
        this["Key"] = KmsKey;
        this["Algorithm"] = "PS256";
        this["Azure.ContainerUrl"] = "https://sample.blob.core.windows.net/audit";
        this["Azure.TenantId"] = "contoso.example";
        this["Azure.ClientId"] = "app";
        this["Azure.ClientSecret"] = "asset:Synthetic";
        this["Aws.Bucket"] = "sample-audit";
        this["Aws.Region"] = "eu-central-1";
        this["Aws.RetentionDays"] = "365";
        this["Aws.AccessKeyId"] = "AKIDEXAMPLE";
        _environment["SUPER_AUDIT_TRAIL_AWS_SECRET_ACCESS_KEY"] = "synthetic";
        this["TimestampUrl"] = "http://timestamp.example/tsa";
        var settings = Read();
        Assert.Equal((SignatureAlgorithm.PS256, KmsKey), (settings.Signer.Algorithm, settings.Signer.KeyId));
        Assert.Equal([typeof(AzureBlobStore), typeof(S3Store)], settings.Stores.Select(store => store.GetType()));
        Assert.NotNull(settings.Timestamps);
    }

    [Fact]
    public void TheTrailIsOffUnlessTheOperatorTurnsItOn()
    {
        _machine.Remove(AuditTrailSettings.Prefix + "Enabled");
        _project[AuditTrailSettings.Prefix + "Enabled"] = "true";
        Assert.Same(AuditTrailSettings.Off, Read());
        // An operator can use the environment of the job. A project cannot.
        _environment["SUPER_AUDIT_TRAIL_ENABLED"] = "true";
        Assert.True(Read().Enabled);
        _environment["SUPER_AUDIT_TRAIL_ENABLED"] = "false";
        Assert.False(Read().Enabled);
        _environment["SUPER_AUDIT_TRAIL_ENABLED"] = "true";
        _environment["SUPER_DISABLED_EXTENSIONS"] = typeof(AuditTrailExtension).FullName!;
        Assert.False(Read().Enabled);
        _environment.Remove("SUPER_DISABLED_EXTENSIONS");
        _environment["SUPER_DISABLED"] = "true";
        Assert.False(Read().Enabled);
    }

    [Theory]
    [InlineData("Enabled", "yes")]
    [InlineData("Directory", null)]
    [InlineData("Directory", "relative")]
    [InlineData("Directory", "//server/share")]
    [InlineData("Signer", null)]
    [InlineData("Signer", "None")]
    [InlineData("Key", "https://sample.vault.azure.net/keys/audit")]
    [InlineData("Algorithm", "RS256")]
    [InlineData("CheckpointRecords", "0")]
    [InlineData("FlushSeconds", "61")]
    [InlineData("MaxMegabytes", "-1")]
    [InlineData("EvidenceMegabytes", "0")]
    [InlineData("EvidenceMegabytes", "102401")]
    [InlineData("EvidenceSeconds", "0")]
    [InlineData("EvidenceSeconds", "3601")]
    [InlineData("Azure.ContainerUrl", "http://sample.blob.core.windows.net/audit")]
    [InlineData("Azure.ClientSecret", "withheld-canary")]
    [InlineData("Azure.TenantId", "contoso.example")]
    [InlineData("Azure.Authority", "http://login.example")]
    [InlineData("Aws.Bucket", "sample-audit")]
    [InlineData("TimestampUrl", "file:///withheld-canary")]
    public void AMistakeTurnsTheTrailOffAndIsReportedWithoutItsText(string name, string? value)
    {
        if (value == null) _machine.Remove(AuditTrailSettings.Prefix + name);
        else this[name] = value;
        // An authority matters only for an application of its own.
        if (name == "Azure.Authority") (this["Azure.TenantId"], this["Azure.ClientId"], this["Azure.ClientSecret"]) = ("contoso.example", "app", "asset:Synthetic");
        // The file may only name an asset. A secret in it is ignored, which leaves the sign-in incomplete.
        if (name == "Azure.ClientSecret") (this["Azure.TenantId"], this["Azure.ClientId"]) = ("contoso.example", "app");
        var messages = new List<string>();
        Assert.Same(AuditTrailSettings.Off, Capture(messages));
        string message = Assert.Single(messages, text => text.Contains("SUPER-D029"));
        Assert.DoesNotContain("withheld-canary", message);
        Assert.DoesNotContain("example", message);
    }

    private AuditTrailSettings Capture(List<string> messages)
    {
        var runtime = System.Reflection.DispatchProxy.Create<UiPath.Robot.Activities.Api.IExecutorRuntime, Super.Extensions.Tests.RecordingExecutorRuntime>();
        using var scope = new RuntimeScope(runtime, null);
        var settings = Read();
        messages.AddRange(((Super.Extensions.Tests.RecordingExecutorRuntime)runtime).Messages);
        return settings;
    }

    [Fact]
    public void AProjectCanOnlyClassifyItsSteps()
    {
        _project[SecurityActivityMap.SettingKey] = """{"Contoso.Export":"file.write"}""";
        Assert.Equal("file.write", Read().Map.Classify("Contoso.Export", null));
        _project[SecurityActivityMap.SettingKey] = "broken";
        var settings = Read();
        Assert.True(settings.Enabled);
        Assert.Null(settings.Map.Classify("Contoso.Export", null));
        _project[AuditTrailSettings.Prefix + "Directory"] = "relative";
        _project[AuditTrailSettings.Prefix + "CaptureInputs"] = "true";
        Assert.False(Read().CaptureInputs);
    }

    [Theory]
    [InlineData("Azure.ClientSecret")]
    [InlineData("Azure.CertificatePassword")]
    [InlineData("Aws.SecretAccessKey")]
    [InlineData("Aws.SessionToken")]
    public void AProjectCannotSupplyOrReplaceASecretOfTheOperator(string name)
    {
        string key = AuditTrailSettings.Prefix + name;
        if (name.StartsWith("Aws")) (this["Signer"], this["Key"]) = ("Kms", KmsKey);
        using var workflow = new SecureString();
        foreach (char letter in "workflow-secret") workflow.AppendChar(letter);
        var credentials = new Dictionary<string, SecureString> { [key] = workflow, ["Synthetic"] = workflow };
        // The operator uses a managed identity or a role. A secret without its tenant would turn the trail off.
        foreach (string value in new[] { "asset:Synthetic", "asset:Missing", "literal" })
        {
            _project[key] = value;
            Assert.Null(Configuration(credentials).ResolveOperatorSecret(key, hostOnly: true));
            Assert.True(AuditTrailSettings.Read(Configuration(credentials)).Enabled);
        }
        // The operator names an asset. Only the host supplies it.
        this[name] = "asset:Synthetic";
        Assert.Equal("synthetic-secret", Configuration(credentials).ResolveOperatorSecret(key, hostOnly: true));
        this[name] = "literal";
        Assert.Null(Configuration(credentials).ResolveOperatorSecret(key, hostOnly: true));
        _environment[RunConfiguration.Variable(key)] = "from-environment";
        var settings = Configuration(credentials);
        Assert.Equal("from-environment", settings.ResolveOperatorSecret(key, hostOnly: true));
        Assert.DoesNotContain("from-environment", settings.Scrub("text from-environment", credentialsOnly: true));
        _environment[RunConfiguration.Variable(key)] = "asset:Missing";
        Assert.ThrowsAny<Exception>(() => Configuration(credentials).ResolveOperatorSecret(key, hostOnly: true));
    }

    [Theory]
    [InlineData("Azure.ClientSecret", "")]
    [InlineData("Azure.CertificatePassword", " ")]
    [InlineData("Aws.SecretAccessKey", "")]
    [InlineData("Aws.SessionToken", " ")]
    public void AnEmptySecretCountsAsNone(string name, string value)
    {
        if (name.StartsWith("Aws")) (this["Signer"], this["Key"]) = ("Kms", KmsKey);
        _environment[RunConfiguration.Variable(AuditTrailSettings.Prefix + name)] = value;
        Assert.True(Read().Enabled);
    }

    [Fact]
    public void ACertificateOfTheMachineIsAWeakerChoice()
    {
        this["Signer"] = "Certificate";
        this["Key"] = new string('0', 40);
        Assert.Same(AuditTrailSettings.Off, Read());
    }

    private sealed class StubSettings(Dictionary<string, string> values) : UiPath.Activities.Api.Base.IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value)
        {
            bool found = values.TryGetValue(key, out var text) & text is T;
            value = found ? (T)(object)text! : default!;
            return found;
        }
    }

    private sealed class Assets : IConfigurationAssetProvider
    {
        public string? GetValue(string name) => name == "Synthetic" ? "synthetic-secret" : null;
    }
}
