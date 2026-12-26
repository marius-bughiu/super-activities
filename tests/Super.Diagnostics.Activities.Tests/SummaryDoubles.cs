using System.Activities;
using System.Collections.Concurrent;
using System.Reflection;
using Super.Diagnostics.Activities.Tests;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

[assembly: SuperExtension(typeof(SharedReceiver))]

namespace Super.Diagnostics.Activities.Tests;

/// <summary>A destination that receives activity events and records through one queue, like the real ones.</summary>
internal sealed class Receiver : IActivityExtension, IRunRecordSink, ISink, IDisposable
{
    private readonly SinkPipeline _queue;
    private int _activities;

    public Receiver() : this(new() { DiagnosticName = "Receiver" }) { }
    internal Receiver(SinkOptions options) => _queue = new(this, options);

    internal ConcurrentQueue<string> Records { get; } = new();
    internal int Activities => _activities;
    internal bool Fails { get; set; }
    internal bool FailActivities { get; init; }
    internal TimeSpan Delay { get; init; }
    public string Name => "Receiver";
    public bool AppliesTo(Activity activity) => true;

    public void OnActivityClosed(ExtensionExecutionContext context)
    {
        if (context.Settings.ShouldEmit(context.State)) _queue.TryEnqueue(new SinkEvent("activity"));
        if (context.IsRoot) context.FlushOnCompletion(() => _queue.Flush());
    }

    public void EnqueueRecord(SinkEvent record)
    {
        if (record.Name == RunSummaryExtension.Kind) Records.Enqueue(record.Properties["Record"]);
        _queue.TryEnqueueExplicit(record);
    }

    async ValueTask ISink.ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        if (Delay != TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
        Interlocked.Add(ref _activities, batch.Count(item => item.Name == "activity"));
        if (Fails || FailActivities && batch.Any(item => item.Name == "activity")) throw new IOException("synthetic");
    }

    public void Dispose() => _queue.Dispose();
}

/// <summary>Found through the project, as after a reload. Keeps its records by workflow instance.</summary>
public sealed class SharedReceiver : IActivityExtension, IRunRecordSink
{
    private static readonly ConcurrentDictionary<string, ConcurrentQueue<string>> Runs = new();
    internal static IEnumerable<string> For(Guid run) => Runs[run.ToString("D")];
    public string Name => "Shared receiver";
    public bool AppliesTo(Activity activity) => false;

    public void EnqueueRecord(SinkEvent record)
    {
        if (record.Name == RunSummaryExtension.Kind)
            Runs.GetOrAdd(record.Properties[TelemetryConventions.WorkflowInstanceId], _ => new()).Enqueue(record.Properties["Record"]);
    }
}

/// <summary>A Robot whose project depends on this package, so that Super Initialize finds the summary itself.</summary>
internal sealed class SummaryRobot
{
    private static readonly string Project = Path.Combine(AppContext.BaseDirectory, "summary-project");
    internal IExecutorRuntime Runtime { get; } = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
    internal Dictionary<string, object> Settings { get; } = [];
    internal List<string> Messages => ((RecordingExecutorRuntime)Runtime).Messages;

    static SummaryRobot()
    {
        Directory.CreateDirectory(Project);
        File.WriteAllText(Path.Combine(Project, "project.json"),
            """{"dependencies":{"M.Super.Diagnostics.Activities":"[1.0.0]","Super.Diagnostics.Activities.Tests":"[1.0.0]"}}""");
    }

    internal static SummaryRobot Create(params Type[] others)
    {
        var robot = new SummaryRobot();
        var runtime = (RecordingExecutorRuntime)robot.Runtime;
        runtime.JobInformation = FakeJobInformation.Create(Project);
        runtime.Settings = new DictionarySettingsReader(robot.Settings);
        robot.Settings[SuperExtensionsSettingKeys.AllowedExtensionTypes] =
            string.Join(",", others.Prepend(typeof(RunSummaryExtension)).Select(type => type.FullName));
        return robot;
    }

    internal void Invoke(Activity root, TextWriter? output = null)
    {
        var job = new WorkflowInvoker(root);
        job.Extensions.Add(Runtime);
        if (output != null) job.Extensions.Add(output);
        job.Invoke(TimeSpan.FromSeconds(30));
    }
}
