using System.Activities;
using System.Activities.XamlIntegration;
using TraceEventType = System.Diagnostics.TraceEventType;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Xaml;
using Super.Extensions;
using Super.TestFixtures;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

/// <summary>One Robot job with a real discovery path and isolated loopback ingestion.</summary>
internal sealed class WorkflowTestHost : IAsyncDisposable
{
    internal static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Workflows");
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    /// <summary>For a job that must deliver everything. A request can take longer than the default of 5 seconds on a busy machine.</summary>
    internal const int FlushSeconds = 20;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _deadline = new(Timeout);
    private readonly Task<List<string>> _receiver;
    private readonly Guid _key = Guid.NewGuid();
    private readonly string _automaticEventName;
    private readonly IExecutorRuntime _robot;
    internal TestRobot Robot => (TestRobot)_robot;

    internal WorkflowTestHost(bool enabled = true, string automaticEventName = "Step")
    {
        _automaticEventName = automaticEventName;
        _listener.Start();
        _receiver = LoopbackIngestion.ReceiveBatchesAsync(_listener, _deadline.Token);
        _robot = TestRobot.Create(Folder, new Settings(new Dictionary<string, object>
        {
            ["Super.AppInsights.Enabled"] = enabled,
            ["Super.AppInsights.LegacyEvents"] = true,
            ["Super.AppInsights.EventName"] = automaticEventName,
            ["Super.AppInsights.InstrumentationKey"] = $"InstrumentationKey={_key};IngestionEndpoint=http://{_listener.LocalEndpoint}/",
            ["Super.AppInsights.FlushTimeoutSeconds"] = FlushSeconds,
            // These fixtures pin the original interleaving of explicit and automatic events.
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100,"exclude":[]}""",
        }));
    }

    internal static Activity Load(string name)
    {
        // Other tests load a second copy of App Insights in a collectible context. Bind the
        // XAML to the same activity types as this host, even before that copy is collected.
        var schema = new XamlSchemaContext([
            typeof(object).Assembly, typeof(XamlXmlReader).Assembly, typeof(Activity).Assembly,
            typeof(ActivityXamlServices).Assembly, typeof(SuperInitialize).Assembly,
            typeof(TrackEvent).Assembly, typeof(WaitForSignal).Assembly
        ]);
        using var reader = new XamlXmlReader(Path.Combine(Folder, name + ".xaml"), schema);
        return ActivityXamlServices.Load(reader, new ActivityXamlServicesSettings { CompileExpressions = true });
    }

    internal WorkflowApplication Create(Activity root, out Task completed)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(root)
        {
            OnUnhandledException = _ => UnhandledExceptionAction.Terminate,
            Aborted = e => done.TrySetException(e.Reason),
            Completed = e =>
            {
                if (e.CompletionState == ActivityInstanceState.Closed) done.TrySetResult();
                else done.TrySetException(e.TerminationException ?? new InvalidOperationException(e.CompletionState.ToString()));
            }
        };
        app.Extensions.Add(_robot);
        completed = done.Task;
        return app;
    }

    internal async Task<(string[] Lines, string[] EventOperations)> Events(Guid workflow, bool expectDisabledWarning = false)
    {
        Assert.False(_deadline.IsCancellationRequested, "Timed out waiting for the workflow to flush.");
        await _deadline.CancelAsync();
        var lines = await _receiver;
        var problems = Robot.Problems;
        if (expectDisabledWarning)
        {
            var warning = Assert.Single(problems);
            Assert.Equal(TraceEventType.Warning, warning.EventType);
            Assert.Contains("Track Event", warning.Message);
            Assert.Contains("disabled", warning.Message, StringComparison.OrdinalIgnoreCase);
        }
        else Assert.Empty(problems);
        var operations = new List<string>();
        var events = lines.Where(line => LoopbackIngestion.Is(line, "EventData")).Select(line => Normalize(line, workflow, operations)).ToArray();
        return (events, operations.ToArray());
    }

    // Validate volatile identifiers and times, then retain only the stable event contract.
    private string Normalize(string line, Guid workflow, List<string> operations)
    {
        using var document = JsonDocument.Parse(line);
        var envelope = document.RootElement;
        Assert.Equal(_key, envelope.GetProperty("iKey").GetGuid());
        Assert.NotEqual(default, envelope.GetProperty("time").GetDateTimeOffset());
        var data = envelope.GetProperty("data");
        var item = data.GetProperty("baseData");
        var name = item.GetProperty("name").GetString();
        var p = item.GetProperty("properties");
        Assert.Equal(workflow, p.GetProperty("WorkflowInstanceId").GetGuid());
        if (name != _automaticEventName)
        {
            var operation = p.GetProperty("OperationId").GetString();
            Assert.NotNull(operation);
            Assert.Matches("^[0-9a-f]{32}$", operation);
            Assert.NotEqual(Guid.Empty.ToString("N"), operation);
            operations.Add(operation);
            var dimensions = p.EnumerateObject()
                .Where(property => property.Name is not ("OperationId" or "WorkflowInstanceId"))
                .OrderBy(property => property.Name, StringComparer.Ordinal)
                .Select(property => $"{property.Name}={property.Value.GetString()}");
            return string.Join(" | ", dimensions.Prepend($"Event | {name}"));
        }
        Assert.False(string.IsNullOrEmpty(p.GetProperty("ActivityInstanceId").GetString()));
        var timed = p.TryGetProperty("DurationMs", out var duration);
        if (timed)
        {
            Assert.True(double.TryParse(duration.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms)
                && double.IsFinite(ms) && ms >= 0, $"Invalid DurationMs value '{duration}'.");
        }
        return string.Join(" | ", name, p.GetProperty("ActivityId").GetString(), p.GetProperty("ActivityName").GetString(),
            p.GetProperty("ActivityType").GetString(), p.GetProperty("State").GetString(), timed ? "DurationMs" : "No duration");
    }

    public async ValueTask DisposeAsync()
    {
        await _deadline.CancelAsync();
        try { await _receiver; }
        finally
        {
            _listener.Dispose();
            _deadline.Dispose();
        }
    }
}
