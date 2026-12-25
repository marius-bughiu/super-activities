using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.TestFixtures;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Activity = System.Activities.Activity;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>A Robot job whose project installs this package. Super Initialize finds the exporter through project.json.</summary>
internal sealed class TestJob : IDisposable
{
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    /// <summary>Select every activity as it ends, so a test can compare the whole tree.</summary>
    internal const string Everything = """{"successPercent":100,"exclude":[]}""";
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory("super-otel-");

    internal Guid Id { get; } = Guid.NewGuid();
    internal IExecutorRuntime Executor { get; } = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
    internal RecordingExecutorRuntime Robot => (RecordingExecutorRuntime)Executor;
    /// <summary>The job runs in a process that another job started for an isolated workflow.</summary>
    internal bool Child { init => (((Information)Robot.JobInformation!).Child, Robot.NewestJobInformation) = (value, value); }
    internal Dictionary<string, object> Settings { get; } = new() { [SuperExtensionsSettingKeys.VolumePolicy] = Everything };
    internal IEnumerable<string> Warnings =>
        Robot.Entries.Where(static entry => entry.Level <= TraceEventType.Warning).Select(static entry => entry.Message);

    /// <param name="collector">Address of the collector.</param>
    /// <param name="summary">Also install the run summary.</param>
    /// <param name="metrics">Send metrics, which are on by default. Tests of traces count requests, so they go without.</param>
    internal TestJob(string? collector = null, bool summary = false, bool metrics = false)
    {
        File.WriteAllText(Path.Combine(_project.FullName, "project.json"),
            summary ? """{"dependencies":{"M.Super.OpenTelemetry.Activities":"[1.0.0]","M.Super.Diagnostics.Activities":"[1.0.0]"}}"""
                : """{"dependencies":{"M.Super.OpenTelemetry.Activities":"[1.0.0]"}}""");
        if (collector != null) Settings[Keys.Endpoint] = collector;
        if (!metrics) Settings[Keys.Metrics] = false;
        var job = DispatchProxy.Create<IRunningJobInformation, Information>();
        ((Information)job).Id = Id;
        ((Information)job).Project = _project.FullName;
        Robot.JobInformation = job;
        Robot.Settings = new ProjectSettings(Settings);
    }

    internal static SuperInitialize Initialize() => new() { AdditionalEvents = WorkflowEvents.Hierarchy | WorkflowEvents.Faults };

    internal static Sequence Workflow(params Activity[] steps)
    {
        var root = new Sequence { DisplayName = "Main", Activities = { Initialize() } };
        foreach (var step in steps) root.Activities.Add(step);
        return root;
    }

    internal static Activity Work(string name, string text = "Hello") => new WriteMessage { DisplayName = name, Message = text };

    /// <summary>Run one of the status activities and keep its result.</summary>
    internal static Activity ReadStatus(List<SuperStatus> seen, Func<OutArgument<SuperStatus>, Activity> read)
    {
        var status = new Variable<SuperStatus>("status");
        return new Sequence
        {
            Variables = { status },
            Activities =
            {
                read(new OutArgument<SuperStatus>(status)),
                new AddToCollection<SuperStatus>
                {
                    Collection = new InArgument<ICollection<SuperStatus>>(_ => seen),
                    Item = new InArgument<SuperStatus>(status)
                }
            }
        };
    }

    /// <summary>Run to the end. The extension flushes before this returns.</summary>
    internal void Run(Activity root, params object[] extensions)
    {
        var invoker = new WorkflowInvoker(root);
        foreach (var extension in extensions.Append(Executor)) invoker.Extensions.Add(extension);
        invoker.Invoke(Limit);
    }

    public void Dispose() => _project.Delete(recursive: true);

    public class Information : DispatchProxy
    {
        internal Guid Id { get; set; }
        internal string Project { get; set; } = "";
        internal bool Child { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name["get_".Length..] switch
        {
            nameof(IRunningJobInformation.JobId) => Id,
            nameof(IRunningJobInformation.ProcessName) => "Order entry",
            nameof(IRunningJobInformation.ProcessVersion) => "1.2.3",
            nameof(IRunningJobInformation.WorkflowFilePath) => "/projects/orders/Main.xaml",
            nameof(IRunningJobInformation.ProjectDirectory) => Project,
            nameof(IRunningJobInformation.IsChildExecutor) => Child,
            _ => null,
        };
    }
}

internal sealed class ProjectSettings(Dictionary<string, object> values) : IActivitiesSettingsReader
{
    public bool TryGetValue<T>(string key, out T value)
    {
        bool found = values.TryGetValue(key, out var raw) && raw is T;
        value = found ? (T)raw! : default!;
        return found;
    }
}

internal sealed class Fail(Exception? error = null) : CodeActivity
{
    protected override void Execute(CodeActivityContext context) => throw error ?? new InvalidOperationException("Bad input");
}

/// <summary>The runtime's own record of who scheduled whom, collected without any code from Super.</summary>
internal sealed class RawRecords : TrackingParticipant
{
    internal Dictionary<string, string?> Parents { get; } = [];
    internal Dictionary<string, ActivityStateRecord> Ended { get; } = [];

    public RawRecords() => TrackingProfile = new TrackingProfile
    {
        ImplementationVisibility = ImplementationVisibility.All,
        Queries = { new ActivityScheduledQuery(), new ActivityStateQuery { States = { "*" } } },
    };

    protected override void Track(TrackingRecord record, TimeSpan timeout)
    {
        if (record is ActivityScheduledRecord scheduled) Parents.Add(scheduled.Child.InstanceId, scheduled.Activity?.InstanceId);
        if (record is ActivityStateRecord state && state.State != ActivityStates.Executing) Ended.Add(state.Activity.InstanceId, state);
    }
}

/// <summary>Environment variables for one test. Tests in this assembly run one after another.</summary>
internal sealed class Variables : IDisposable
{
    private readonly (string Name, string? Value)[] _previous;

    internal Variables(params (string Name, string? Value)[] values)
    {
        _previous = values.Select(static pair => (pair.Name, Environment.GetEnvironmentVariable(pair.Name))).ToArray();
        foreach (var (name, value) in values) Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose()
    {
        foreach (var (name, value) in _previous) Environment.SetEnvironmentVariable(name, value);
    }

    // A developer or a build agent can have its own collector. No test may send anything to it.
    [ModuleInitializer]
    internal static void RemoveInheritedSettings()
    {
        // Real jobs of this user keep the identities of their metrics in the usual folder.
        MetricSlot.Folder = Path.Combine(AppContext.BaseDirectory, "MetricSlots");
        foreach (string name in Environment.GetEnvironmentVariables().Keys)
            if (name.StartsWith("OTEL_", StringComparison.Ordinal) || name.StartsWith("SUPER_OPENTELEMETRY_", StringComparison.Ordinal))
                Environment.SetEnvironmentVariable(name, null);
    }
}
