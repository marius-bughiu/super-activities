using System.Activities;
using System.Activities.Statements;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.Json.Activities;
using Super.TestFixtures;
using UiPath.Activities.Api.Base;
using UiPath.IntegrationService.Activities.Runtime.Activities;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Governance.Activities.Tests;

/// <summary>A Robot stand-in with a sink that checks every record against its published schema.</summary>
internal sealed class AiUsageJob : IDisposable
{
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private static readonly string[] Variables =
        ["SUPER_GOVERNANCE_AI_BUDGET", "SUPER_GOVERNANCE_AI_BUDGET_LIMIT", "SUPER_GOVERNANCE_AI_CATALOG",
         "SUPER_GOVERNANCE_AI_CATALOG_OVERRIDE", "SUPER_GOVERNANCE_AI_USAGE_DIRECTORY"];
    private readonly IExecutorRuntime _runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
    private readonly DirectoryInfo _root = TemporaryFolder();

    internal string Directory => Path.Combine(_root.FullName, "usage");
    internal Dictionary<string, string> Settings { get; } = [];
    internal Dictionary<string, string> Machine { get; } = [];
    internal string ProcessName { get; set; } = "Invoice import";
    internal Guid? JobId { get; set; }
    internal Func<SuperInitialize> Initialize { get; set; } = () => new();
    internal List<string> Log => ((RecordingExecutorRuntime)_runtime).Messages;
    internal Sink Received { get; } = new();

    internal AiUsageJob()
    {
        SuperExtensions.Clear();
        Clear();
        Environment.SetEnvironmentVariable(Variables[4], Directory);
        UseMachine();
    }

    /// <summary>Take the machine file from this job again after another fixture replaced it.</summary>
    internal void UseMachine() =>
        MachineConfiguration.Source = () => Machine.Count == 0 ? null : new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(Machine));

    private static void Clear()
    {
        foreach (var name in Variables) Environment.SetEnvironmentVariable(name, null);
    }

    internal static DirectoryInfo TemporaryFolder()
    {
        // TMPDIR on macOS often includes /var, which is a symlink.
        var folder = System.IO.Directory.CreateTempSubdirectory("super-ai-usage-tests-");
        return OperatingSystem.IsMacOS() && folder.FullName.StartsWith("/var/", StringComparison.Ordinal)
            ? new("/private" + folder.FullName) : folder;
    }

    /// <summary>Text of an Integration Service step, in the form that UiPath's public guide describes.</summary>
    internal static string Design(string connector)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(Encoding.UTF8.GetBytes($$$"""{"Version":1,"Metadata":{"ConnectorKey": "{{{connector}}}","ObjectName":"generate"}}"""));
        return Convert.ToBase64String(packed.ToArray());
    }

    internal static ConnectorActivity GenAi(bool fails = false) =>
        new() { DisplayName = "Summarize the claim of Dana Example", Configuration = Design("uipath-uipath-airdk"), Fails = fails };

    internal static Activity Swallow(Activity step) => new TryCatch
    {
        Try = step, Catches = { new Catch<Exception> { Action = new ActivityAction<Exception> { Handler = new Sequence() } } }
    };

    internal RunConfiguration Configuration => new(new Values(Settings), _runtime);

    /// <summary>A Robot whose project depends on this package, so that Super Initialize finds the counter itself.</summary>
    internal IExecutorRuntime Host(params Type[] extensions)
    {
        string project = _root.CreateSubdirectory("project").FullName;
        File.WriteAllText(Path.Combine(project, "project.json"),
            """{"dependencies":{"M.Super.Governance.Activities":"[1.0.0]","Super.Governance.Activities.Tests":"[1.0.0]"}}""");
        Settings[SuperExtensionsSettingKeys.AllowedExtensionTypes] = string.Join(",", extensions.Select(type => type.FullName));
        return Prepare(project);
    }

    private IExecutorRuntime Prepare(string? project = null)
    {
        var information = DispatchProxy.Create<IRunningJobInformation, Information>();
        (((Information)(object)information).Name, ((Information)(object)information).Project, ((Information)(object)information).Job) = (ProcessName, project, JobId);
        ((RecordingExecutorRuntime)_runtime).JobInformation = information;
        ((RecordingExecutorRuntime)_runtime).Settings = new Values(Settings);
        return _runtime;
    }

    internal Exception? Run(params Activity[] steps) => Run(steps, []);

    internal Exception? Run(Activity[] steps, IActivityExtension[] others, bool count = true)
    {
        var root = new Sequence { DisplayName = "Main", Activities = { Initialize() } };
        foreach (var step in steps) root.Activities.Add(step);
        var invoker = new WorkflowInvoker(root);
        IActivityExtension[] extensions = [.. others, .. count ? [Extension()] : Array.Empty<IActivityExtension>(), Received];
        invoker.UseSuperExtensions(root, extensions, projectSettings: Configuration);
        invoker.Extensions.Add(Prepare());
        return Record.Exception(() => invoker.Invoke(Limit));
    }

    /// <summary>The counter with this job's settings. It sends a record after each call unless the test sets an interval.</summary>
    internal AiUsageExtension Extension(TimeSpan interval = default)
    {
        using var scope = new RuntimeScope(_runtime, Configuration);
        return new(AiUsageSettings.Read(SuperExtensions.CurrentSettings) with { Interval = interval });
    }

    /// <summary>The usage at the end of the last run.</summary>
    internal JsonElement Usage => Received.Records(AiUsageReport.Kind)[^1].GetProperty("ai");

    /// <summary>Run a workflow that waits for a signal between its parts. The host saves and releases it each time.</summary>
    internal async Task<Exception?> RunParts(int parts, Func<Activity[]> steps)
    {
        var store = new MemoryInstanceStore();
        Guid id = default;
        Exception? error = null;
        for (int part = 1; part <= parts; part++)
        {
            var root = new Sequence { DisplayName = "Main", Activities = { Initialize() } };
            foreach (var step in steps()) root.Activities.Add(step);
            var app = new WorkflowApplication(root) { InstanceStore = store };
            app.UseSuperExtensions(root, [Extension(), Received], projectSettings: Configuration);
            app.Extensions.Add(Prepare());
            var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            app.Idle = _ => idle.TrySetResult();
            app.Unloaded = _ => unloaded.TrySetResult();
            app.OnUnhandledException = e => { error = e.UnhandledException; return UnhandledExceptionAction.Terminate; };
            if (part == 1)
            {
                id = app.Id;
                app.Run(Limit);
            }
            else
            {
                app.Load(id, Limit);
                app.ResumeBookmark(WaitForSignal.BookmarkName, null, Limit);
            }
            if (part < parts)
            {
                await idle.Task.WaitAsync(Limit);
                app.Unload(Limit);
            }
            await unloaded.Task.WaitAsync(Limit);
        }
        return error;
    }

    /// <summary>A coded workflow of the job. One that starts another has a run for each.</summary>
    internal CodedRun Code(string name) => CodedRun.Begin(name, Prepare(), extensions: [Extension(), Received]);

    internal JsonElement[] Budgets => Received.Records(SecurityRecord.Name)
        .Where(item => item.GetProperty(TelemetrySchema.Prefix + "security.event").GetString() == SecurityRecord.AiBudgetKind).ToArray();

    public void Dispose()
    {
        Clear();
        MachineConfiguration.Source = MachineConfiguration.EmptySource;
        _root.Delete(recursive: true);
    }

    internal sealed class Values(Dictionary<string, string> values) : IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value)
        {
            bool found = values.TryGetValue(key, out var text) & text is T;
            value = found ? (T)(object)text! : default!;
            return found;
        }
    }

    public class Information : DispatchProxy
    {
        internal string? Name { get; set; }
        internal string? Project { get; set; }
        internal Guid? Job { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_ProcessName" => Name,
            "get_ProjectDirectory" => Project,
            "get_JobId" => Job ?? Guid.Empty,
            _ => method?.ReturnType is { IsValueType: true } type && type != typeof(void) ? Activator.CreateInstance(type) : null
        };
    }

    internal sealed class Sink : IActivityExtension, IRunRecordSink, ISpanSink
    {
        private readonly List<SinkEvent> _events = [];
        internal List<SpanRecord> Spans { get; } = [];
        public string Name => "Test sink";
        public bool AcceptsSpans => true;
        public bool AppliesTo(Activity activity) => false;
        public void EnqueueRecord(SinkEvent record) { lock (_events) _events.Add(record); }
        public void OnSpan(SpanRecord span) => Spans.Add(span);
        public void FlushSpans() { }

        internal JsonElement[] Records(string name)
        {
            string schema = name == AiUsageReport.Kind ? "usage.schema.json" : "security.schema.json";
            SinkEvent[] events;
            lock (_events) events = _events.Where(item => item.Name == name).ToArray();
            return events.Select(item =>
            {
                Assert.Empty(JsonSchemaValidator.Validate(item.Properties["Record"], AiUsageData.Read(schema)));
                return JsonDocument.Parse(item.Properties["Record"]).RootElement;
            }).ToArray();
        }

        internal string Text { get { lock (_events) return string.Join('\n', _events.SelectMany(item => item.Properties.Values)); } }
    }
}

internal static class AiUsageData
{
    internal static string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ai-usage", file));
}

/// <summary>An activity of another Super package. It asks for the budget, makes its calls and reports them.</summary>
internal sealed class AskModel(params AiCall[] calls) : CodeActivity
{
    internal static AiCall Call(long input = 100, long output = 20, decimal? cost = null, string? currency = "USD") => new()
    {
        Outcome = AiCallOutcome.Completed, Operation = "chat", Provider = "example", Model = "demo-model",
        InputTokens = input, OutputTokens = output, Cost = cost, CostCurrency = currency, Duration = TimeSpan.FromSeconds(2)
    };

    internal int Made { get; private set; }

    protected override void Execute(CodeActivityContext context)
    {
        foreach (var call in calls)
        {
            SuperExtensions.EnsureAiBudget(context);
            Made++;
            SuperExtensions.TryRecordAiCall(context, this, call);
        }
    }
}
