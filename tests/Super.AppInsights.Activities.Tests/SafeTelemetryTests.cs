using System.Activities;
using System.Activities.Statements;
using System.Data;
using System.Net;
using System.Reflection;
using System.Security;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.ApplicationInsights.Extensibility;
using Newtonsoft.Json.Linq;
using Super.Extensions;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

/// <summary>
/// DP-01, end to end: what reaches Application Insights from argument capture and from Track Event never
/// carries a secret, and uses the safe forms.
/// </summary>
public sealed class SafeTelemetryTests : IDisposable
{
    private const string Secret = "s3cret-value";

    public SafeTelemetryTests()
    {
        SuperExtensions.Clear();
        SuperRuntime.ProjectSettings = null;
    }

    public void Dispose()
    {
        SuperExtensions.Clear();
        SuperRuntime.ProjectSettings = null;
    }

    [Fact]
    public void CapturedArguments_NeverCarrySecrets_AndUseTheSafeForms()
    {
        var channel = Register(captureArguments: true);

        Run(SecretsProbe.Create("Probe"), captureArguments: true);

        var properties = EventFor(channel, "Probe").Properties;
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
        AssertNoSecretAnywhere(channel);
    }

    [Fact]
    public void CapturedArguments_AreLeftOut_ForAnActivityTheProjectExcludes()
    {
        var channel = Register(captureArguments: true);

        Run(SecretsProbe.Create("Private: read the vault"), captureArguments: true);

        var properties = EventFor(channel, "Private: read the vault").Properties;
        Assert.DoesNotContain(properties.Keys, k => k.StartsWith("Arg.", StringComparison.Ordinal));
        AssertNoSecretAnywhere(channel);
    }

    [Fact]
    public void TrackEvent_NeverSendsSecrets_AndUsesTheSafeForms()
    {
        var channel = Register(captureArguments: false);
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

        Run(TrackEventWith(props), captureArguments: false);

        var properties = Assert.Single(channel.Sent.OfType<EventTelemetry>(), e => e.Name == "OrderPlaced").Properties;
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
        AssertNoSecretAnywhere(channel);
    }

    [Fact]
    public void TrackEvent_JudgesItsPropertiesAsOneObject_AndChecksTheirNames()
    {
        var channel = Register(captureArguments: false);

        Run(TrackEventWith(new Dictionary<string, object>
        {
            ["Name"] = "Authorization",
            ["Value"] = "Bearer " + Secret,
            ["{\"\\u0070assword\":\"" + Secret + "\"}"] = 1,
            ["Customer"] = "Acme",
        }), captureArguments: false);

        var properties = Assert.Single(channel.Sent.OfType<EventTelemetry>(), e => e.Name == "OrderPlaced").Properties;
        Assert.Equal("Authorization", properties["Name"]);
        Assert.Equal("[redacted]", properties["Value"]);
        Assert.Equal("Acme", properties["Customer"]);
        Assert.DoesNotContain(properties.Keys, name => name.Contains("u0070", StringComparison.Ordinal));
        AssertNoSecretAnywhere(channel);
    }

    [Fact]
    public void CapturedArguments_AreOneObject_SoAKeyArgumentNamingASecretWithholdsTheValue()
    {
        var channel = Register(captureArguments: true);

        Run(new AddToDictionaryProbe { DisplayName = "Add", Key = new InArgument<string>("password"), Value = new InArgument<string>(Secret) }, captureArguments: true);
        Run(new AddToDictionaryProbe { DisplayName = "Add count", Key = new InArgument<string>("count"), Value = new InArgument<string>("5") }, captureArguments: true);

        var withheld = EventFor(channel, "Add").Properties;
        Assert.False(withheld.ContainsKey("Arg.Key")); // a sensitive name
        Assert.Equal("[redacted]", withheld["Arg.Value"]);
        Assert.Equal("5", EventFor(channel, "Add count").Properties["Arg.Value"]);
        AssertNoSecretAnywhere(channel);
    }

    [Fact]
    public void CapturedArguments_JudgeTheValueByEveryLabel_EvenOneThatIsntCaptured()
    {
        var channel = Register(captureArguments: true);
        var key = new Variable<string>("key", "password");

        // An InOut Key isn't captured while outputs aren't, but it still labels the Value.
        Run(new Sequence
        {
            Variables = { key },
            Activities = { new InOutKeyProbe { DisplayName = "Set", Key = new InOutArgument<string>(key), Value = new InArgument<string>(Secret) } },
        }, captureArguments: true);

        var properties = EventFor(channel, "Set").Properties;
        Assert.False(properties.ContainsKey("Arg.Key"));
        Assert.Equal("[redacted]", properties["Arg.Value"]);
        AssertNoSecretAnywhere(channel);
    }

    [Fact]
    public void TrackEvent_LeavesOutTheProjectsOwnSensitiveNames()
    {
        SuperRuntime.ProjectSettings = new Settings(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.SensitiveNames] = "iban",
        });
        var channel = Register(captureArguments: false);

        Run(TrackEventWith(new Dictionary<string, object> { ["CustomerIban"] = Secret, ["Customer"] = "Acme" }), captureArguments: false);

        var properties = Assert.Single(channel.Sent.OfType<EventTelemetry>(), e => e.Name == "OrderPlaced").Properties;
        Assert.False(properties.ContainsKey("CustomerIban"));
        Assert.Equal("Acme", properties["Customer"]);
    }

    [Fact]
    public void TrackEvent_UsesTheRulesOfTheRunThatSendsIt()
    {
        // Another workflow in this process initialized last, without the "iban" name its project adds.
        SuperRuntime.ProjectSettings = new Settings(new Dictionary<string, object>());
        var runtime = DispatchProxy.Create<IExecutorRuntime, RunRuntime>();
        ((RunRuntime)(object)runtime).RunSettings = new Settings(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.SensitiveNames] = "iban",
        });
        var channel = Register(captureArguments: false);
        var invoker = new WorkflowInvoker(new Sequence
        {
            Activities = { TrackEventWith(new Dictionary<string, object> { ["CustomerIban"] = Secret, ["Customer"] = "Acme" }) },
        });
        invoker.Extensions.Add(runtime); // the Robot provides IExecutorRuntime, with this run's settings

        invoker.Invoke();

        var properties = Assert.Single(channel.Sent.OfType<EventTelemetry>(), e => e.Name == "OrderPlaced").Properties;
        Assert.False(properties.ContainsKey("CustomerIban"));
        Assert.Equal("Acme", properties["Customer"]);
    }

    private static StubTelemetryChannel Register(bool captureArguments)
    {
        var channel = new StubTelemetryChannel();
        AppInsights.Register(
            new AppInsightsSettings { InstrumentationKey = "x", CaptureArguments = captureArguments },
            new TelemetryConfiguration
            {
                ConnectionString = "InstrumentationKey=00000000-0000-0000-0000-000000000000",
                TelemetryChannel = channel,
            });
        return channel;
    }

    private static void Run(Activity activity, bool captureArguments)
    {
        var root = new Sequence { Activities = { activity } };
        var invoker = new WorkflowInvoker(root);
        invoker.UseSuperExtensions(root, captureArguments);
        invoker.Invoke();
    }

    private static TrackEvent TrackEventWith(Dictionary<string, object> props) => new()
    {
        EventName = new InArgument<string>("OrderPlaced"),
        Properties = new InArgument<Dictionary<string, object>>(_ => props),
    };

    private static EventTelemetry EventFor(StubTelemetryChannel channel, string displayName)
        => channel.Sent.OfType<EventTelemetry>()
            .Single(e => e.Name == "Activity" && e.Properties.TryGetValue("ActivityName", out var n) && n == displayName);

    private static void AssertNoSecretAnywhere(StubTelemetryChannel channel)
    {
        foreach (var telemetry in channel.Sent.OfType<EventTelemetry>())
        {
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

    /// <summary>A Robot runtime that returns this run's project settings.</summary>
    public class RunRuntime : DispatchProxy
    {
        public IActivitiesSettingsReader? RunSettings { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "get_" + nameof(IExecutorRuntime.Settings))
            {
                return RunSettings;
            }

            var returnType = targetMethod?.ReturnType;
            return returnType is not null && returnType.IsValueType && returnType != typeof(void)
                ? Activator.CreateInstance(returnType)
                : null;
        }
    }

    private sealed class Settings : IActivitiesSettingsReader
    {
        private readonly Dictionary<string, object> _values;

        public Settings(Dictionary<string, object> values) => _values = values;

        public bool TryGetValue<T>(string key, out T value)
        {
            if (_values.TryGetValue(key, out var raw) && raw is T typed)
            {
                value = typed;
                return true;
            }
            value = default!;
            return false;
        }
    }

    /// <summary>An activity whose arguments hold secrets and the types DP-01 formats.</summary>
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
