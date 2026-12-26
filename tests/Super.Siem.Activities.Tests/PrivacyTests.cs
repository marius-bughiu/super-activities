using System.Activities;
using System.Activities.Statements;
using System.Security;
using Super.Extensions;
using UiPath.Activities.System;
using UiPath.Core.Activities;
using UiPath.Credentials.Activities;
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
        string? sensitive = null, string? policy = null)
    {
        var inputs = new Dictionary<string, string>();
        if (rules != null) inputs[SuperExtensionsSettingKeys.ActivityRules] = rules;
        if (sensitive != null) inputs[SuperExtensionsSettingKeys.SensitiveNames] = sensitive;
        if (policy != null) inputs[SuperExtensionsSettingKeys.RedactionPolicy] = policy;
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

    // The project joins the password into an address. The name of the argument says nothing about it.
    [Fact]
    public void APasswordThatAStepReadIsMaskedInLaterRecords()
    {
        var password = new Variable<SecureString>();
        InArgument<string> address = new(context => "https://example.invalid/?p=" + new System.Net.NetworkCredential("", password.Get(context)).Password);
        Run(new Sequence
        {
            Variables = { password },
            Activities =
            {
                new GetRobotCredential { AssetName = "Portal", Secret = Canary, Password = password },
                new NetHttpRequest { RequestUrl = address },
                SecurityActivityTests.Send(Canary, [])
            }
        }, rules: """[{"displayName":"*","arguments":["AssetName","RequestUrl"]}]""");
        Assert.Equal("https://example.invalid/?p=[redacted:secret]", _memory.Actions[1].Input("RequestUrl"));
        Assert.Contains("https://example.invalid/?p=[redacted:secret]", _observer.Seen);
        Assert.DoesNotContain(Canary, _memory.Text + string.Join('\n', _observer.Seen));
    }

    // These activities name the credential in another input. Their real argument names are in tools/siem.
    [Theory]
    [InlineData("Get Username/Password", null)]
    [InlineData("Get Username/Password", """[{"displayName":"*","arguments":["OrchestratorCredentialName","OrchestratorFolderPath","Target"]}]""")]
    [InlineData("Read the portal login", null, "OrchestratorFolderPath")]
    [InlineData("Read the portal login", """[{"displayName":"*","arguments":["OrchestratorCredentialName","OrchestratorFolderPath","Target"]}]""",
        "OrchestratorFolderPath")]
    public void OtherCredentialActivitiesNeverRecordTheNameOfTheCredential(string displayName, string? rules, params string[] recorded)
    {
        Run(new Sequence
        {
            Activities =
            {
                new GetUsernamePasswordX
                {
                    DisplayName = displayName, CredentialName = Canary + 1, OrchestratorCredentialName = Canary + 2, OrchestratorFolderPath = "Training"
                },
                new GetSecureCredential { Target = Canary + 3 }
            }
        }, rules: rules);
        Assert.Equal(["credential.read", "credential.read"], _memory.Actions.Select(record => record.Kind()));
        // UiPath's default exclusion *password* matches the label of the first activity, so none of its inputs are read.
        Assert.Equal([recorded, []], _memory.Actions.Select(Inputs));
        Assert.DoesNotContain(Canary, _memory.Text);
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

    // The project owns these rules and the operator owns the destination.
    [Theory]
    [InlineData("Record,service.name,host.name,user.name,activity.clr_type", null)]
    [InlineData(null, """{"mode":"drop","patterns":["security"]}""")]
    public void RulesForNamesAndWholeEventsCannotWithholdARecord(string? sensitive, string? policy)
    {
        Run(new GetRobotCredential(), captureInputs: false, sensitive: sensitive, policy: policy);
        var record = Assert.Single(_memory.Actions);
        Assert.Equal((typeof(GetRobotCredential).FullName, Environment.MachineName), (record.Text(ActivityClrType), record.Text(HostName)));
    }

    // A project can still hide a text from every destination.
    [Theory]
    [InlineData("mask", "Read [redacted]")]
    [InlineData("drop", "[redacted]")]
    public void TheRedactionPolicyStillAppliesToEachText(string mode, string step)
    {
        Run(new GetRobotCredential { DisplayName = "Read Jane", AssetName = "Jane" }, policy: $$"""{"mode":"{{mode}}","patterns":["Jane"]}""");
        var record = Assert.Single(_memory.Actions);
        Assert.Equal("credential.read", record.Kind());
        Assert.Equal(step, record.Step());
        Assert.DoesNotContain("Jane", _memory.Text);
    }

    // Super did not resolve these values. Only their format shows what they are.
    [Fact]
    public void ARecognizedCredentialNeverReachesARecord()
    {
        string token = "glpat-" + new string('x', 20);
        var accepted = new List<bool>();
        Run(new Sequence
        {
            Activities =
            {
                new GetRobotCredential { DisplayName = "Read " + token, AssetName = "Asset " + token },
                new NetHttpRequest { RequestUrl = "https://orders:synthetic@intranet/export" },
                new SendMail { Body = "Server=db;User Id=orders;Password=synthetic;Encrypt=true" },
                SecurityActivityTests.Send(token, accepted)
            }
        }, rules: """[{"displayName":"*","arguments":["AssetName","RequestUrl","Body"]}]""");
        Assert.Equal(("Read [redacted]", "Asset [redacted]"), (_memory.Actions[0].Step(), _memory.Actions[0].Input("AssetName")));
        Assert.Equal("https://orders:[redacted]@intranet/export", _memory.Actions[1].Input("RequestUrl"));
        Assert.Equal("Server=db;User Id=orders;Password=[redacted];Encrypt=true", _memory.Actions[2].Input("Body"));
        // A masked label would no longer name the event, so the event stays out.
        Assert.Equal([false], accepted);
        Assert.Equal(3, _memory.Actions.Length);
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
