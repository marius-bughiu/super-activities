using System.Activities;
using System.Activities.XamlIntegration;
using TraceEventType = System.Diagnostics.TraceEventType;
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
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _deadline = new(Timeout);
    private readonly Task<List<string>> _receiver;
    private readonly Guid _key = Guid.NewGuid();
    private readonly IExecutorRuntime? _previousHost = SuperRuntime.Host;
    private readonly IActivitiesSettingsReader? _previousSettings = SuperRuntime.ProjectSettings;
    private readonly IExecutorRuntime _robot;
    internal TestRobot Robot => (TestRobot)_robot;

    internal WorkflowTestHost(bool enabled = true)
    {
        _listener.Start();
        _receiver = LoopbackIngestion.ReceiveBatchesAsync(_listener, _deadline.Token);
        _robot = TestRobot.Create(Folder, new Settings(new Dictionary<string, object>
        {
            ["Super.AppInsights.Enabled"] = enabled,
            ["Super.AppInsights.EventName"] = "Step",
            ["Super.AppInsights.InstrumentationKey"] = $"InstrumentationKey={_key};IngestionEndpoint=http://{_listener.LocalEndpoint}/",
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

    internal async Task<string[]> Events(Guid workflow)
    {
        Assert.False(_deadline.IsCancellationRequested, "Timed out waiting for the workflow to flush.");
        await _deadline.CancelAsync();
        var lines = await _receiver;
        Assert.DoesNotContain(Robot.Log, message => message.EventType is TraceEventType.Error or TraceEventType.Warning);
        return lines.Select(line => Normalize(line, workflow)).ToArray();
    }

    // Validate volatile identifiers and times, then retain only the stable event contract.
    private string Normalize(string line, Guid workflow)
    {
        using var document = JsonDocument.Parse(line);
        var envelope = document.RootElement;
        Assert.Equal(_key, envelope.GetProperty("iKey").GetGuid());
        Assert.NotEqual(default, envelope.GetProperty("time").GetDateTimeOffset());
        var data = envelope.GetProperty("data");
        Assert.Equal("EventData", data.GetProperty("baseType").GetString());
        var item = data.GetProperty("baseData");
        var name = item.GetProperty("name").GetString();
        if (name != "Step") return $"Event | {name}";
        var p = item.GetProperty("properties");
        Assert.Equal(workflow, p.GetProperty("WorkflowInstanceId").GetGuid());
        Assert.False(string.IsNullOrEmpty(p.GetProperty("ActivityInstanceId").GetString()));
        return string.Join(" | ", name, p.GetProperty("ActivityId").GetString(), p.GetProperty("ActivityName").GetString(),
            p.GetProperty("ActivityType").GetString(), p.GetProperty("State").GetString());
    }

    public async ValueTask DisposeAsync()
    {
        SuperRuntime.Host = _previousHost;
        SuperRuntime.ProjectSettings = _previousSettings;
        await _deadline.CancelAsync();
        try { await _receiver; }
        finally
        {
            _listener.Dispose();
            _deadline.Dispose();
        }
    }
}
