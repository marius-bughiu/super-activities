using System.Activities;
using System.Activities.Statements;
using System.Security;
using Super.Extensions;
using UiPath.Core.Activities;
using UiPath.Mail.SMTP.Activities;
using UiPath.Web.Activities.Http;
using Xunit;
using static Super.Extensions.TelemetryConventions;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

public sealed class PrivacyTests
{
    private const string Canary = "withheld-canary";
    private readonly Memory _memory = new();
    private readonly Observer _observer = new();

    private void Run(Activity root, bool captureInputs = true, string? rules = null, string? map = null, bool outputs = false,
        string? sensitive = null)
    {
        var inputs = new Dictionary<string, string>();
        if (rules != null) inputs[SuperExtensionsSettingKeys.ActivityRules] = rules;
        if (sensitive != null) inputs[SuperExtensionsSettingKeys.SensitiveNames] = sensitive;
        if (outputs) inputs[SuperExtensionsSettingKeys.CaptureOutputArguments] = "true";
        Assert.Null(SecurityTestData.Run(root, [_observer, Forwarder(_memory, captureInputs, map)], inputs, captureArguments: true));
    }

    private static string[] Inputs(System.Text.Json.JsonElement record) =>
        [.. record.EnumerateObject().Where(field => field.Name.StartsWith(ArgumentPrefix)).Select(field => field.Name[ArgumentPrefix.Length..])];

    [Fact]
    public void ValuesCapturedForAnotherExtensionAreNotRecorded()
    {
        Run(new Sequence { Activities = { new GetRobotCredential { AssetName = Canary }, new StartProcess { FileName = Canary } } },
            captureInputs: false, rules: """[{"displayName":"*","arguments":["AssetName","FileName"]}]""");
        Assert.Contains(Canary, _observer.Seen);
        Assert.Equal(2, _memory.Actions.Length);
        Assert.DoesNotContain(Canary, _memory.Text);
    }

    [Fact]
    public void CredentialsAssetsAndSecretsNeverReachARecord()
    {
        var (user, value) = (new Variable<string>(), new Variable<string>());
        var (password, secret) = (new Variable<SecureString>(), new Variable<SecureString>());
        Run(new Sequence
        {
            Variables = { user, value, password, secret },
            Activities =
            {
                new GetRobotCredential { AssetName = "Portal", FolderPath = "Training", User = Canary + 1, Secret = Canary + 2, Username = user, Password = password },
                new GetRobotAsset { AssetName = "Region", Text = Canary + 3, Value = value },
                new GetSecret { AssetName = "Signing", Text = Canary + 4, Secret = secret },
                new NetHttpRequest { RequestUrl = "https://example.invalid/orders", OAuthToken = value, Certificate = secret },
                new SendMail { Password = user, Body = "Order exported" }
            }
        }, outputs: true, rules: """
            [{"displayName":"*","level":"Span+Arguments","arguments":["AssetName","FolderPath","Username","Password","Value","Secret",
              "RequestUrl","OAuthToken","Certificate","Response","Body"]}]
            """);

        // The other extension proves that the outputs were available to this run.
        Assert.Contains(Canary + 1, _observer.Seen);
        Assert.Contains(Canary + 3, _observer.Seen);
        Assert.Contains("response body", _observer.Seen);
        Assert.DoesNotContain(Canary, _memory.Text);
        Assert.DoesNotContain("response body", _memory.Text);
        Assert.Equal([["AssetName", "FolderPath"], ["AssetName"], ["AssetName"], ["RequestUrl", "Certificate"], ["Body"]], _memory.Actions.Select(Inputs));
        // A listed input of a sensitive type leaves only the marker that every other destination shows.
        Assert.Equal("[redacted:SecureString]", _memory.Actions[3].Input("Certificate"));
        Assert.Equal(("Portal", "Training"), (_memory.Actions[0].Input("AssetName"), _memory.Actions[0].Input("FolderPath")));
    }

    [Fact]
    public void ARuleHasToListEveryOtherInput()
    {
        Run(new Sequence
        {
            Activities =
            {
                new NetHttpRequest { RequestUrl = "https://example.invalid/orders" },
                new StartProcess { FileName = "tool", Arguments = Canary },
                new SendMail { Body = new string('a', 257) }
            }
        }, rules: """
            [{"displayName":"StartProcess","arguments":["FileName"]},{"displayName":"SendMail","arguments":["Body"]}]
            """);
        // An oversized value is left out rather than cut.
        Assert.Equal([[], ["FileName"], []], _memory.Actions.Select(Inputs));
        Assert.Equal("tool", _memory.Actions[1].Input("FileName"));
        Assert.DoesNotContain(Canary, _memory.Text);
    }

    [Theory]
    [InlineData("""[{"displayName":"Lookup","arguments":["AssetName","Region"]}]""", "asset.read")]
    [InlineData("""[{"displayName":"Lookup","arguments":["AssetName","Region"],"securityEvent":"http.request"}]""", "http.request")]
    public void AStepThatReadsSecretsNeverRecordsMoreThanTheAssetItUsed(string rules, string kind)
    {
        // Relabeling the step in a rule must not widen the list.
        Run(new Lookup { AssetName = "Portal", Region = Canary }, rules: rules,
            map: $$"""{"{{typeof(Lookup).FullName}}":"asset.read"}""");
        var record = Assert.Single(_memory.Actions);
        Assert.Equal(kind, record.Kind());
        Assert.Equal(["AssetName"], Inputs(record));
        Assert.DoesNotContain(Canary, _memory.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SensitiveNamesAndResolvedCredentialsAreWithheldEverywhere(bool captureInputs)
    {
        const string variable = "SUPER_SIEM_TEST_PROBE";
        Environment.SetEnvironmentVariable(variable, Canary);
        try
        {
            var accepted = new List<bool>();
            Run(new Sequence
            {
                Activities =
                {
                    new ResolveCredential { Variable = variable },
                    new GetRobotCredential { DisplayName = "Read " + Canary, AssetName = "Asset " + Canary, FolderPath = "Training" },
                    SecurityActivityTests.Send(Canary, accepted)
                }
            }, captureInputs, sensitive: "FolderPath");
            var record = Assert.Single(_memory.Actions);
            // The dispatcher replaces a text that repeats a credential before any extension sees it.
            Assert.Equal(captureInputs ? ["AssetName"] : [], Inputs(record));
            if (captureInputs) Assert.Equal("Configuration details withheld.", record.Input("AssetName"));
            Assert.Equal([false], accepted);
            Assert.DoesNotContain(Canary, _memory.Text);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    [Fact]
    public void APolicyThatWithholdsRecordsStopsEveryEvent()
    {
        Run(new Sequence { Activities = { new GetRobotCredential() } }, sensitive: "Record");
        Assert.Empty(_memory.Records);
    }

    [Fact]
    public void ExceptionTextsInInputsAreHiddenFromEveryExtensionWhileInputsAreRecorded()
    {
        var root = new Failure { Error = new InArgument<Exception>(_ => new InvalidOperationException(Canary)) };
        Run(root, captureInputs: false);
        Assert.Contains(_observer.Seen, text => text.Contains(Canary));
        _observer.Seen.Clear();
        Run(root);
        Assert.DoesNotContain(_observer.Seen, text => text.Contains(Canary));
    }

    private sealed class Observer : IActivityExtension
    {
        public string Name => "Capture observer";
        public bool CapturesArguments => true;
        internal HashSet<string> Seen { get; } = [];
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityClosed(ExtensionExecutionContext context) => Seen.UnionWith(context.Arguments.Values.OfType<string>());
    }

    private sealed class Lookup : CodeActivity
    {
        public InArgument<string> AssetName { get; set; } = new();
        public InArgument<string> Region { get; set; } = new();
        protected override void Execute(CodeActivityContext context) { }
    }

    private sealed class Failure : CodeActivity
    {
        public InArgument<Exception> Error { get; set; } = new();
        protected override void Execute(CodeActivityContext context) { }
    }

    private sealed class ResolveCredential : CodeActivity
    {
        internal string Variable { get; init; } = "";
        protected override void Execute(CodeActivityContext context)
        {
#pragma warning disable SUPEREXP001
            Assert.NotNull(SuperExtensions.ConfigurationForRun(context).Resolve("Probe.Secret", secret: true, environmentVariable: Variable));
#pragma warning restore SUPEREXP001
        }
    }
}
