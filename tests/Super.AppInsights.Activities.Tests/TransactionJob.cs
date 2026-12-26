using System.Activities;
using System.Activities.Statements;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Super.Extensions;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

/// <summary>One item as the ingestion endpoint receives it.</summary>
internal sealed record Received(string Kind, DateTime Time, IReadOnlyDictionary<string, string> Tags, JsonElement Data, string Raw)
{
    internal static Received Parse(string line)
    {
        using var document = JsonDocument.Parse(line);
        var envelope = document.RootElement.Clone();
        var data = envelope.GetProperty("data");
        return new(data.GetProperty("baseType").GetString()!, envelope.GetProperty("time").GetDateTime(),
            envelope.GetProperty("tags").EnumerateObject().ToDictionary(tag => tag.Name, tag => tag.Value.GetString()!),
            data.GetProperty("baseData"), line);
    }

    internal string Name => Data.GetProperty("name").GetString()!;
    internal string Id => Data.GetProperty("id").GetString()!;
    internal bool Success => Data.GetProperty("success").GetBoolean();
    internal TimeSpan Duration => TimeSpan.Parse(Data.GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
    internal string? Operation => Tags.GetValueOrDefault("ai.operation.id");
    internal string? Parent => Tags.GetValueOrDefault("ai.operation.parentId");
    internal string? OperationName => Tags.GetValueOrDefault("ai.operation.name");
    internal (string?, string?, string?) Role => (Tags.GetValueOrDefault("ai.cloud.role"),
        Tags.GetValueOrDefault("ai.cloud.roleInstance"), Tags.GetValueOrDefault("ai.application.ver"));
    internal string? this[string dimension] =>
        Data.TryGetProperty("properties", out var all) && all.TryGetProperty(dimension, out var value) ? value.GetString() : null;
}

/// <summary>
/// A job of the process Order entry whose project installs this package. Super Initialize finds the extension
/// through project.json, and the real exporter sends to a loopback endpoint.
/// </summary>
internal sealed class TransactionJob
{
    internal const string ProcessName = "Order entry";
    private readonly bool _reject;

    internal Guid Id { get; } = Guid.NewGuid();
    internal IExecutorRuntime Executor { get; }
    internal TestRobot Robot => (TestRobot)Executor;
    internal Dictionary<string, object> Settings { get; } = new()
    {
        [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100,"exclude":[]}""",
        [AppInsightsSettingKeys.FlushTimeoutSeconds] = WorkflowTestHost.FlushSeconds,
    };
    internal Exception? Error { get; private set; }

    internal TransactionJob(bool reject = false)
    {
        _reject = reject;
        Executor = TestRobot.Create(WorkflowTestHost.Folder, new Settings(Settings), Id);
        Robot.Publish(ProcessName);
    }

    internal static SuperInitialize Initialize() => new() { AdditionalEvents = WorkflowEvents.Hierarchy | WorkflowEvents.Faults };

    internal static Sequence Workflow(params Activity[] steps)
    {
        var root = new Sequence { DisplayName = "Main", Activities = { Initialize() } };
        foreach (var step in steps) root.Activities.Add(step);
        return root;
    }

    internal static Activity Work(string name) => new WriteMessage { DisplayName = name, Message = "Hello" };

    /// <summary>Run to the end and return everything except the exporter's own metric.</summary>
    internal async Task<Received[]> Run(Activity root, params object[] extensions)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Settings[AppInsightsSettingKeys.InstrumentationKey] =
            $"InstrumentationKey={Guid.NewGuid()};IngestionEndpoint=http://{listener.LocalEndpoint}/";
        using var deadline = new CancellationTokenSource(WorkflowTestHost.Timeout);
        var receiver = LoopbackIngestion.ReceiveBatchesAsync(listener, deadline.Token, _reject);
        try
        {
            var invoker = new WorkflowInvoker(root);
            foreach (var extension in extensions.Append(Executor)) invoker.Extensions.Add(extension);
            Error = await Record.ExceptionAsync(() =>
                Task.Run(() => invoker.Invoke(WorkflowTestHost.Timeout)).WaitAsync(deadline.Token));
        }
        finally { await deadline.CancelAsync(); }
        var items = (await receiver).Select(Received.Parse).ToArray();
        Assert.All(items.Where(static item => item.Kind == "MetricData"), static item => Assert.Contains("_OTELRESOURCE_", item.Raw));
        return items.Where(static item => item.Kind != "MetricData").ToArray();
    }
}
