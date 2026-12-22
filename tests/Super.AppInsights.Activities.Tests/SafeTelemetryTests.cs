using System.Activities;
using System.Activities.Statements;
using System.Data;
using System.Net;
using System.Security;
using Newtonsoft.Json.Linq;
using Super.Extensions;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

/// <summary>
/// Exercises filtering of captured arguments and Track Event properties at the sink boundary.
/// </summary>
public sealed class SafeTelemetryTests
{
    private const string Secret = "s3cret-value";

    [Fact]
    public void CapturedArguments_NeverCarrySecrets_AndUseTheSafeForms()
    {
        using var host = new TelemetryHost(new AppInsightsSettings { CaptureArguments = true });

        host.Run(SecretsProbe.Create("Probe"));

        var properties = EventFor(host.Sink, "Probe").Properties;
        Assert.False(properties.ContainsKey("Arg.Password"));
        Assert.False(properties.ContainsKey("Arg.Fetched")); // an output
        Assert.Equal("[redacted:NetworkCredential]", properties["Arg.Login"]);
        Assert.Equal("[redacted:SecureString]", properties["Arg.Pin"]);
        Assert.Equal("DataTable(rows: 2; columns: Name:String, Amount:Decimal)", properties["Arg.Orders"]);
        Assert.Equal("DataRow(columns: Name:String, Amount:Decimal)", properties["Arg.Line"]);
        Assert.Contains("\"user\":\"ana\"", properties["Arg.Payload"]);
        Assert.Contains("\"token\":\"[redacted]\"", properties["Arg.Payload"]);
        Assert.Equal("System.InvalidOperationException: boom", properties["Arg.Error"]);
        Assert.Equal("2026-12-16T10:30:00.0000000Z", properties["Arg.When"]);
        Assert.Equal("{\"grant_type\":\"client_credentials\",\"client_secret\":\"[redacted]\"}", properties["Arg.Body"]);
        Assert.Equal("{\"ClientId\":\"app\",\"ClientSecret\":\"[redacted]\"}", properties["Arg.Auth"]);
        Assert.EndsWith("...[truncated, 5000 chars]", properties["Arg.Message"]);
        Assert.Equal(ValueRedaction.DefaultMaxLength + "...[truncated, 5000 chars]".Length, properties["Arg.Message"].Length);
        AssertNoSecretAnywhere(host.Sink);
    }

    [Fact]
    public void CapturedArguments_AreLeftOut_ForAnActivityTheProjectExcludes()
    {
        using var host = new TelemetryHost(new AppInsightsSettings { CaptureArguments = true });

        host.Run(SecretsProbe.Create("Private: read the vault"));

        var properties = EventFor(host.Sink, "Private: read the vault").Properties;
        Assert.DoesNotContain(properties.Keys, k => k.StartsWith("Arg.", StringComparison.Ordinal));
        AssertNoSecretAnywhere(host.Sink);
    }

    [Fact]
    public void TrackEvent_NeverSendsSecrets_AndUsesTheSafeForms()
    {
        using var host = new TelemetryHost();
        var orders = Orders();
        var props = new Dictionary<string, object>
        {
            ["OrderId"] = 42,
            ["Password"] = Secret,
            ["Login"] = new NetworkCredential("ana", Secret),
            ["Pin"] = SecureText(Secret),
            ["Orders"] = orders,
            ["Row"] = orders.Rows[1],
            ["Payload"] = JObject.Parse($"{{\"user\":\"ana\",\"apiKey\":\"{Secret}\"}}"),
            ["Error"] = new InvalidOperationException("boom"),
            ["When"] = new DateTime(2026, 12, 16, 10, 30, 0, DateTimeKind.Utc),
            ["Nested"] = new Dictionary<string, object> { ["token"] = Secret, ["login"] = new NetworkCredential("ana", Secret), ["ok"] = 1 },
            ["Long"] = new string('x', 5000),
            ["Response"] = $"{{\"access_token\":\"{Secret}\",\"expires_in\":3600}}",
            ["Headers"] = new List<KeyValuePair<string, string>> { new("Authorization", "Bearer " + Secret), new("Accept", "application/json") },
            ["Auth"] = new ApiAuth("app", Secret),
        };

        host.Run(TrackEventWith(props));

        var properties = Assert.Single(host.Sink.Sent, e => e.Name == "OrderPlaced").Properties;
        Assert.Equal("42", properties["OrderId"]);
        Assert.False(properties.ContainsKey("Password"));
        Assert.Equal("[redacted:NetworkCredential]", properties["Login"]);
        Assert.Equal("[redacted:SecureString]", properties["Pin"]);
        Assert.Equal("DataTable(rows: 2; columns: Name:String, Amount:Decimal)", properties["Orders"]);
        Assert.Equal("DataRow(columns: Name:String, Amount:Decimal)", properties["Row"]);
        Assert.Equal("{\"user\":\"ana\",\"apiKey\":\"[redacted]\"}", properties["Payload"]);
        Assert.Equal("System.InvalidOperationException: boom", properties["Error"]);
        Assert.Equal("2026-12-16T10:30:00.0000000Z", properties["When"]);
        Assert.Equal("{\"token\":\"[redacted]\",\"login\":\"[redacted:NetworkCredential]\",\"ok\":1}", properties["Nested"]);
        Assert.EndsWith("...[truncated, 5000 chars]", properties["Long"]);
        Assert.Equal("{\"access_token\":\"[redacted]\",\"expires_in\":3600}", properties["Response"]);
        Assert.Equal("[{\"Key\":\"Authorization\",\"Value\":\"[redacted]\"},{\"Key\":\"Accept\",\"Value\":\"application/json\"}]", properties["Headers"]);
        Assert.Equal("{\"ClientId\":\"app\",\"ClientSecret\":\"[redacted]\"}", properties["Auth"]);
        AssertNoSecretAnywhere(host.Sink);
    }

    [Fact]
    public void TrackEvent_JudgesItsPropertiesAsOneObject_AndChecksTheirNames()
    {
        using var host = new TelemetryHost();

        host.Run(TrackEventWith(new Dictionary<string, object>
        {
            ["Name"] = "Authorization",
            ["Value"] = "Bearer " + Secret,
            ["{\"\\u0070assword\":\"" + Secret + "\"}"] = 1,
            ["Customer"] = "Acme",
        }));

        var properties = Assert.Single(host.Sink.Sent, e => e.Name == "OrderPlaced").Properties;
        Assert.Equal("Authorization", properties["Name"]);
        Assert.Equal("[redacted]", properties["Value"]);
        Assert.Equal("Acme", properties["Customer"]);
        Assert.DoesNotContain(properties.Keys, name => name.Contains("u0070", StringComparison.Ordinal));
        AssertNoSecretAnywhere(host.Sink);
    }

    [Fact]
    public void CapturedArguments_AreOneObject_SoAKeyArgumentNamingASecretWithholdsTheValue()
    {
        using var host = new TelemetryHost(new AppInsightsSettings { CaptureArguments = true });

        host.Run(new AddToDictionaryProbe { DisplayName = "Add", Key = new InArgument<string>("password"), Value = new InArgument<string>(Secret) });
        host.Run(new AddToDictionaryProbe { DisplayName = "Add count", Key = new InArgument<string>("count"), Value = new InArgument<string>("5") });

        var withheld = EventFor(host.Sink, "Add").Properties;
        Assert.False(withheld.ContainsKey("Arg.Key")); // a sensitive name
        Assert.Equal("[redacted]", withheld["Arg.Value"]);
        Assert.Equal("5", EventFor(host.Sink, "Add count").Properties["Arg.Value"]);
        AssertNoSecretAnywhere(host.Sink);
    }

    [Fact]
    public void CapturedArguments_JudgeTheValueByEveryLabel_EvenOneThatIsntCaptured()
    {
        using var host = new TelemetryHost(new AppInsightsSettings { CaptureArguments = true });
        var key = new Variable<string>("key", "password");

        // An InOut Key isn't captured while outputs aren't, but it still labels the Value.
        host.Run(new Sequence
        {
            Variables = { key },
            Activities = { new InOutKeyProbe { DisplayName = "Set", Key = new InOutArgument<string>(key), Value = new InArgument<string>(Secret) } },
        });

        var properties = EventFor(host.Sink, "Set").Properties;
        Assert.False(properties.ContainsKey("Arg.Key"));
        Assert.Equal("[redacted]", properties["Arg.Value"]);
        AssertNoSecretAnywhere(host.Sink);
    }

    [Fact]
    public void TrackEvent_LeavesOutTheProjectsOwnSensitiveNames()
    {
        var settings = new Settings(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.SensitiveNames] = "iban",
        });
        using var host = new TelemetryHost();

        host.Run(TrackEventWith(new Dictionary<string, object> { ["CustomerIban"] = Secret, ["Customer"] = "Acme" }), projectSettings: settings);

        var properties = Assert.Single(host.Sink.Sent, e => e.Name == "OrderPlaced").Properties;
        Assert.False(properties.ContainsKey("CustomerIban"));
        Assert.Equal("Acme", properties["Customer"]);
    }

    [Fact]
    public void TrackEventHonorsTheSameRulesAsCallbacksOnAReflectionHostWithoutARobot()
    {
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings { CaptureArguments = true }, sink);
        SuperExtensions.Clear();
        try
        {
            SuperExtensions.Register(client);
            var root = new Sequence
            {
                Activities =
                {
                    new CompatibilityInitializer(),
                    SecretsProbe.Create("Probe"),
                    TrackEventWith(new() { ["CustomerCode"] = Secret, ["Message"] = new string('m', 5000) })
                }
            };
            new WorkflowInvoker(root).Invoke(TimeSpan.FromSeconds(15));
            client.Flush();
            Assert.Equal(SuperAttachPath.Reflection, AttachStatusStore.Last!.Path);
            var captured = EventFor(sink, "Probe").Properties["Arg.Message"];
            Assert.Equal(8 + "...[truncated, 5000 chars]".Length, captured.Length);
            var properties = Assert.Single(sink.Sent, e => e.Name == "OrderPlaced").Properties;
            Assert.Equal(captured, properties["Message"]);
            Assert.DoesNotContain("CustomerCode", properties.Keys);
            AssertNoSecretAnywhere(sink);
        }
        finally { SuperExtensions.Clear(); }
    }

    private sealed class CompatibilityInitializer : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => SuperInitialize.Bind(context, default, new()
        {
            [SuperExtensionsSettingKeys.MaxValueLength] = "8",
            [SuperExtensionsSettingKeys.SensitiveNames] = "CustomerCode"
        });
    }

    [Fact]
    public void TrackEvent_UsesTheRulesOfTheRunThatSendsIt()
    {
        // A caller has different settings than the nested workflow.
        using var outer = new RuntimeScope(null, new Settings(new Dictionary<string, object>()));
        var runtime = TestRobot.Create(settings: new Settings(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.SensitiveNames] = "iban",
        }));
        using var host = new TelemetryHost();
        host.Run(TrackEventWith(new Dictionary<string, object> { ["CustomerIban"] = Secret, ["Customer"] = "Acme" }), runtime);

        var properties = Assert.Single(host.Sink.Sent, e => e.Name == "OrderPlaced").Properties;
        Assert.False(properties.ContainsKey("CustomerIban"));
        Assert.Equal("Acme", properties["Customer"]);
    }

    private static TrackEvent TrackEventWith(Dictionary<string, object> props) => new()
    {
        EventName = new InArgument<string>("OrderPlaced"),
        EventProperties = props.ToDictionary(p => p.Key, p => (InArgument)new InArgument<object>(_ => p.Value)),
    };

    private static RecordedEvent EventFor(RecordingSink sink, string displayName)
        => sink.Sent
            .Single(e => e.Name == "Activity" && e.Properties.TryGetValue("ActivityName", out var n) && n == displayName);

    private static void AssertNoSecretAnywhere(RecordingSink sink)
    {
        foreach (var telemetry in sink.Sent)
        {
            Assert.DoesNotContain(Secret, telemetry.Name);
            Assert.All(telemetry.Properties, p =>
            {
                Assert.DoesNotContain(Secret, p.Key);
                Assert.DoesNotContain(Secret, p.Value);
            });
        }
    }

    private static SecureString SecureText(string text)
    {
        var secure = new SecureString();
        foreach (char c in text)
        {
            secure.AppendChar(c);
        }
        secure.MakeReadOnly();
        return secure;
    }

    private static DataTable Orders()
    {
        var table = new DataTable("Orders");
        table.Columns.Add("Name", typeof(string));
        table.Columns.Add("Amount", typeof(decimal));
        table.Rows.Add("first", 1.5m);
        table.Rows.Add(Secret, 2m);
        return table;
    }

    public sealed record ApiAuth(string ClientId, string ClientSecret);

    /// <summary>An activity whose Key argument is InOut, and so isn't captured unless outputs are.</summary>
    public sealed class InOutKeyProbe : CodeActivity
    {
        public InOutArgument<string> Key { get; set; } = new();

        public InArgument<string> Value { get; set; } = new();

        protected override void Execute(CodeActivityContext context)
        {
        }
    }

    /// <summary>An activity shaped like Add To Dictionary: a Key argument and a Value argument.</summary>
    public sealed class AddToDictionaryProbe : CodeActivity
    {
        public InArgument<string> Key { get; set; } = new();

        public InArgument<string> Value { get; set; } = new();

        protected override void Execute(CodeActivityContext context)
        {
        }
    }

    public sealed class SecretsProbe : CodeActivity
    {
        public InArgument<string> Message { get; set; } = new();
        public InArgument<string> Password { get; set; } = new();
        public InArgument<NetworkCredential> Login { get; set; } = new();
        public InArgument<SecureString> Pin { get; set; } = new();
        public InArgument<DataTable> Orders { get; set; } = new();
        public InArgument<DataRow> Line { get; set; } = new();
        public InArgument<JObject> Payload { get; set; } = new();
        public InArgument<Exception> Error { get; set; } = new();
        public InArgument<DateTime> When { get; set; } = new();
        public InArgument<string> Body { get; set; } = new();
        public InArgument<ApiAuth> Auth { get; set; } = new();
        public OutArgument<string> Fetched { get; set; } = new();

        public static SecretsProbe Create(string displayName)
        {
            var table = SafeTelemetryTests.Orders();
            return new SecretsProbe
            {
                DisplayName = displayName,
                Message = new InArgument<string>(new string('m', 5000)),
                Password = new InArgument<string>(Secret),
                Login = new InArgument<NetworkCredential>(_ => new NetworkCredential("ana", Secret)),
                Pin = new InArgument<SecureString>(_ => SecureText(Secret)),
                Orders = new InArgument<DataTable>(_ => table),
                Line = new InArgument<DataRow>(_ => table.Rows[1]),
                Payload = new InArgument<JObject>(_ => JObject.Parse($"{{\"user\":\"ana\",\"token\":\"{Secret}\"}}")),
                Error = new InArgument<Exception>(_ => new InvalidOperationException("boom")),
                When = new InArgument<DateTime>(new DateTime(2026, 12, 16, 10, 30, 0, DateTimeKind.Utc)),
                Body = new InArgument<string>($"{{\"grant_type\":\"client_credentials\",\"client_secret\":\"{Secret}\"}}"),
                Auth = new InArgument<ApiAuth>(_ => new ApiAuth("app", Secret)),
                Fetched = new OutArgument<string>(),
            };
        }

        protected override void Execute(CodeActivityContext context) => Fetched.Set(context, Secret);
    }
}
