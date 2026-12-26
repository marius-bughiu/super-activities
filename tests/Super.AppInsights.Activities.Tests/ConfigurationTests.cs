using System.Activities;
using System.Activities.Statements;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text.Json;
using Azure.Identity;
using Super.Extensions;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.AppInsights.Activities.Tests;

// This assembly runs tests serially. Limit process overrides to the invocation under test.
public sealed class ConfigurationTests
{
    private const string Connection = "SUPER_APPINSIGHTS_CONNECTION_STRING";
    private const string Standard = "APPLICATIONINSIGHTS_CONNECTION_STRING";
    private const string Principal = "Super.AppInsights.ClientSecret";
    private const string AppType = "Super.AppInsights.Activities.AppInsightsActivityExtension";
    private const string Client = "22222222-2222-2222-2222-222222222222";
    private const string Tenant = "11111111-1111-1111-1111-111111111111";

    [Fact]
    public void LoopbackFixturesCannotInheritAMachineDestination()
    {
        Assert.Same(MachineConfiguration.EmptySource, MachineConfiguration.Source);
        Assert.Empty(MachineConfiguration.Read());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task EnvironmentRoutesAutomaticAndStandaloneEvents(bool initialize, bool superOverride)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var key = Guid.NewGuid();
        var connection = $"InstrumentationKey={key};IngestionEndpoint=http://{listener.LocalEndpoint}/";
        using var preferred = new Variable(Connection, superOverride ? connection : null);
        using var fallback = new Variable(Standard, superOverride ? "invalid-fallback" : connection);
        using var sensitive = new Variable("SUPER_EXTENSIONS_SENSITIVE_NAMES", "InternalReference");
        using var flush = new Variable("SUPER_APPINSIGHTS_FLUSH_TIMEOUT_SECONDS", WorkflowTestHost.FlushSeconds.ToString());
        // Exercise both a Robot with a Studio default and a standalone job without a settings feature.
        var runtime = TestRobot.Create(WorkflowTestHost.Folder, initialize ? new Settings(new()
        {
            [AppInsightsSettingKeys.InstrumentationKey] = "invalid-project",
        }) : null);
        var root = new Sequence();
        if (initialize) root.Activities.Add(new SuperInitialize());
        root.Activities.Add(new TrackEvent
        {
            EventName = "OrderPlaced",
            EventProperties = { ["InternalReference"] = new InArgument<string>("private-payload") },
        });

        using var deadline = new CancellationTokenSource(WorkflowTestHost.Timeout);
        var receiver = LoopbackIngestion.ReceiveBatchesAsync(listener, deadline.Token);
        List<string> payload;
        try
        {
            var invoker = new WorkflowInvoker(root);
            invoker.Extensions.Add(runtime);
            await Task.Run(() => invoker.Invoke(WorkflowTestHost.Timeout)).WaitAsync(deadline.Token);
        }
        finally
        {
            await deadline.CancelAsync();
            payload = await receiver;
        }

        var placed = Assert.Single(payload, item => LoopbackIngestion.Is(item, "EventData"));
        Assert.Contains("OrderPlaced", placed);
        Assert.Equal(initialize ? 1 : 0, payload.Count(item => LoopbackIngestion.Is(item, "RequestData")));
        Assert.All(payload, item =>
        {
            Assert.DoesNotContain("private-payload", item);
            using var envelope = JsonDocument.Parse(item);
            Assert.Equal(key, envelope.RootElement.GetProperty("iKey").GetGuid());
        });
        var log = ((TestRobot)runtime).Log;
        Assert.Single(log, m => m.Message.Contains(AppInsightsSettingKeys.InstrumentationKey) && m.Message.Contains("Environment"));
        Assert.Empty(((TestRobot)runtime).Problems);
        Assert.DoesNotContain(log, m => m.Message.Contains(key.ToString()) || m.Message.Contains("invalid-") || m.Message.Contains("InternalReference"));
    }

    [Theory]
    [InlineData("SUPER_DISABLED", "true", true)]
    [InlineData("SUPER_DISABLED", "true", false)]
    [InlineData("SUPER_DISABLED_EXTENSIONS", AppType, true)]
    [InlineData("SUPER_DISABLED_EXTENSIONS", AppType, false)]
    public void OperationalSwitchesStopBothRegisteredAndStandaloneSenders(string variable, string value, bool initialize)
    {
        using var disabled = new Variable(variable, value);
        using var endpoint = new Variable(Connection, "private-invalid-endpoint");
        var runtime = TestRobot.Create(WorkflowTestHost.Folder);
        var root = new Sequence();
        if (initialize) root.Activities.Add(new SuperInitialize());
        root.Activities.Add(new TrackEvent { EventName = "First" });
        root.Activities.Add(new TrackEvent { EventName = "Second" });
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(runtime);
        invoker.Invoke(WorkflowTestHost.Timeout);
        var log = ((TestRobot)runtime).Log;
        Assert.DoesNotContain(log, m => m.Message.Contains("dormant") || m.Message.Contains("Track Event") ||
            m.Message.Contains(AppInsightsSettingKeys.InstrumentationKey) || m.Message.Contains("private-invalid-endpoint"));
        if (variable == "SUPER_DISABLED") Assert.Contains(variable, Assert.Single(log).Message);

        using var host = new TelemetryHost();
        host.Run(new TrackEvent { EventName = "HostEvent" });
        Assert.Empty(host.Sink.Sent);
    }

    [Fact]
    public void AnUnrelatedExclusionLeavesTheRegisteredSenderActive()
    {
        using var exclude = new Variable("SUPER_DISABLED_EXTENSIONS", "Other.Extension");
        using var host = new TelemetryHost();
        host.Run(new TrackEvent { EventName = "HostEvent" });
        Assert.Single(host.Sink.Sent, item => item.Name == "HostEvent");
    }

    [Fact]
    public void WorkflowCanProvideConnectionAssetWithoutExposingEitherInputToTelemetry()
    {
        var runtime = TestRobot.Create(WorkflowTestHost.Folder, new Settings(new()
        {
            [AppInsightsSettingKeys.InstrumentationKey] = "asset:Destination",
        }));
        using var secret = new SecureString();
        foreach (var character in "private-credential") secret.AppendChar(character);
        var values = new Dictionary<string, string> { ["Destination"] = "private-invalid-connection" };
        var credentials = new Dictionary<string, SecureString> { [Principal] = secret };
        var init = new SuperInitialize
        {
            Configuration = new InArgument<Dictionary<string, string>>(_ => values),
            Credentials = new InArgument<Dictionary<string, SecureString>>(_ => credentials),
        };
        var invoker = new WorkflowInvoker(init);
        invoker.Extensions.Add(runtime);
        invoker.Invoke(WorkflowTestHost.Timeout);
        var log = ((TestRobot)runtime).Log;
        Assert.Contains(log, m => m.Message.Contains(AppInsightsSettingKeys.InstrumentationKey) && m.Message.Contains("Asset"));
        Assert.Contains("Invalid connection string", Assert.Single(log, m => m.EventType == TraceEventType.Error).Message);
        Assert.DoesNotContain(log, m => m.Message.Contains("Destination") || m.Message.Contains("private-"));

        using var host = new TelemetryHost(new AppInsightsSettings { CaptureArguments = true });
        host.Run(init);
        var item = Assert.Single(host.Sink.Sent, e => e.Properties.GetValueOrDefault("ActivityName") == "Super Initialize");
        Assert.DoesNotContain(item.Properties.Keys, k => k is "Arg.Configuration" or "Arg.Credentials");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingConnectionAssetUsesTheAttachFailurePolicy(bool failJob)
    {
        var runtime = TestRobot.Create(WorkflowTestHost.Folder, new Settings(new()
        {
            [SuperExtensionsSettingKeys.FailJobOnAttachFailure] = failJob,
            [AppInsightsSettingKeys.InstrumentationKey] = "asset:private-missing",
        }));
        var invoker = new WorkflowInvoker(new Sequence
        {
            Activities = { new SuperInitialize(), new TrackEvent { EventName = "OrderPlaced" } },
        });
        invoker.Extensions.Add(runtime);
        if (failJob)
        {
            var error = Assert.Throws<SuperAttachException>(() => invoker.Invoke(WorkflowTestHost.Timeout));
            Assert.DoesNotContain("private-missing", error.ToString());
        }
        else invoker.Invoke(WorkflowTestHost.Timeout);
        var log = ((TestRobot)runtime).Log;
        Assert.Contains(log, m => m.Message.Contains("could not attach", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(log, m => m.Message.Contains("private-missing"));
    }

#pragma warning disable SUPEREXP001
    [Fact]
    public void ServicePrincipalResolvesCredentialOnceAndRejectsPlainStudioSecrets()
    {
        const string endpoint = "InstrumentationKey=00000000-0000-0000-0000-000000000000";
        var settings = new AppInsightsSettings { Authentication = " ServicePrincipal ", TenantId = Tenant, ClientId = Client };
        var provider = new AssetProvider();
        var project = new Settings(new() { [Principal] = "private-plaintext" });
        var plain = new RunConfiguration(project, environment: _ => null);
        Assert.Throws<AppInsightsIdentityException>(() => AppInsightsIdentity.Create(settings, endpoint, plain));
        var runtime = TestRobot.Create();
        var effective = new RunConfiguration(project, runtime, provider: provider,
            environment: key => key == AppInsightsIdentity.SecretVariable ? "asset:private-name" : null);
        // Only construct credentials. This test never requests a token.
        for (var i = 0; i < 2; i++)
            Assert.IsType<ClientSecretCredential>(AppInsightsIdentity.Create(settings, endpoint, effective));
        Assert.Equal(1, provider.Calls);
        var message = Assert.Single(((TestRobot)runtime).Log).Message;
        Assert.Contains(Principal, message);
        Assert.Contains("Asset", message);
        Assert.DoesNotContain("private-", message);
        Assert.DoesNotContain("private-", effective.Resolve(Principal, secret: true)!.ToString());
        using var environment = new Variable(AppInsightsIdentity.SecretVariable, null);
        Assert.Throws<AppInsightsIdentityException>(() => AppInsightsIdentity.Create(settings, endpoint, project));
    }

    private sealed class AssetProvider : IConfigurationAssetProvider
    {
        internal int Calls { get; private set; }
        public string? GetValue(string name)
        {
            Calls++;
            return name == "private-name" ? "private-secret" : null;
        }
    }
#pragma warning restore SUPEREXP001

    [Fact]
    public async Task StandaloneCredentialsAreScopedToOneBindingAndDisposedAfterTheLastLease()
    {
        var settings = new AppInsightsSettings
        {
            Authentication = " serviceprincipal ", TenantId = Tenant, ClientId = Client,
            InstrumentationKey = $"InstrumentationKey={Guid.NewGuid()};EndpointSuffix=applicationinsights.azure.com",
        };
        var firstReader = new RunConfiguration(environment: key => key == AppInsightsIdentity.SecretVariable ? "synthetic" : null);
        var nextReader = new RunConfiguration(environment: _ => null);
        using var first = new TrackEvent.RunWarnings();
        using var other = new TrackEvent.RunWarnings();
        var sender = first.SenderFor(settings, firstReader);
        Assert.NotSame(StandaloneSender.Shared, sender);
        Assert.Same(sender, first.SenderFor(settings, firstReader));
        Assert.NotSame(sender, other.SenderFor(settings, firstReader));
        using var lease = sender.Acquire(settings, (message, _) => Assert.Fail(message), firstReader)!;
        Assert.NotNull(lease);

        var changed = first.SenderFor(settings, nextReader);
        Assert.NotSame(sender, changed);
        var warnings = new List<string>();
        Assert.Null(changed.Acquire(settings, (message, _) => warnings.Add(message), nextReader));
        Assert.Contains(AppInsightsIdentity.SecretVariable, Assert.Single(warnings));
        Assert.False(lease.Delivery.Completion.IsCompleted);
        lease.Dispose();
        await lease.Delivery.Completion.WaitAsync(WorkflowTestHost.Timeout);
    }

    [Fact]
    public async Task WorkflowCompletionDisposesTheCredentialSender()
    {
        var probe = new CredentialProbe();
        // The unselected branch registers Track Event's real per-workflow services.
        // Construct a sender but never submit telemetry or ask Azure for a token.
        var root = new If
        {
            Condition = true,
            Then = probe,
            Else = new TrackEvent { EventName = "Unused" },
        };
        new WorkflowInvoker(root).Invoke(WorkflowTestHost.Timeout);
        Assert.NotNull(probe.Completion);
        await probe.Completion.WaitAsync(WorkflowTestHost.Timeout);
    }

    private sealed class CredentialProbe : CodeActivity
    {
        internal Task? Completion { get; private set; }

        protected override void Execute(CodeActivityContext context)
        {
            var settings = new AppInsightsSettings
            {
                Authentication = "ServicePrincipal", TenantId = Tenant, ClientId = Client,
                InstrumentationKey = $"InstrumentationKey={Guid.NewGuid()};EndpointSuffix=applicationinsights.azure.com",
            };
            var reader = new RunConfiguration(environment: key => key == AppInsightsIdentity.SecretVariable ? "synthetic" : null);
            var sender = context.GetExtension<TrackEvent.RunWarnings>().SenderFor(settings, reader);
            using var lease = sender.Acquire(settings, (message, _) => Assert.Fail(message), reader);
            Assert.NotNull(lease);
            Completion = lease.Delivery.Completion;
        }
    }

    private sealed class Variable : IDisposable
    {
        private readonly string _name;
        private readonly string? _previous;
        public Variable(string name, string? value)
        {
            _name = name;
            _previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }
        public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
    }
}
