using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using System.Text.Json;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

/// <summary>
/// The parts of a job in different processes. They share only what a Robot is documented to hand over: the
/// arguments as JSON and the saved workflow. The processes are started here and not by a Robot.
/// </summary>
public sealed class SeparateProcessTests : IDisposable
{
    private const string TraceArgument = "in_TraceParent";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory();

    public SeparateProcessTests() => File.WriteAllText(Path.Combine(_project.FullName, "project.json"),
        """{"dependencies":{"Super.Extensions.Tests":"[1.0.0]"}}""");

    public void Dispose() => _project.Delete(recursive: true);

    private sealed record Report(string? TraceId, int Segment, string? SegmentId, string? Previous, string? Parent, string[] Events);

    [Fact]
    public async Task AChildWithoutSuperInitializeReportsInTheTraceOfItsParent()
    {
        string? sent = null;
        RunContext? parent = null;
        var context = new Variable<string>("context");
        Run(new Sequence
        {
            Variables = { context },
            Activities =
            {
                new SuperInitialize(),
                new GetTraceContext { TraceParent = new(context) },
                new Use(c => parent = SuperExtensions.ContextForRun(c)) { Text = new(context), Seen = text => sent = text }
            }
        });

        var arguments = JsonSerializer.Serialize(new Dictionary<string, string?> { [TraceArgument] = sent });
        var child = await Start("isolated", arguments);
        Assert.Equal((parent!.TraceId, 1, (string?)null), (child.TraceId, child.Segment, child.Previous));
        // The parent has no span sink here, so the child continues what the parent itself could name.
        Assert.Equal(sent![36..52], child.Parent);
        Assert.NotEqual(parent.SegmentId, child.SegmentId);
        Assert.Equal(["Step:Executing", "Step:Closed"], child.Events);

        // Nobody asked for telemetry of this one.
        Assert.Equal((null, 0), await Start("isolated", "{}") is var silent ? (silent.TraceId, silent.Events.Length) : default);
    }

    [Fact]
    public async Task AWorkflowThatResumesInAnotherProcessContinuesItsRun()
    {
        var store = new MemoryInstanceStore();
        RunContext? first = null;
        var app = new WorkflowApplication(Suspending(c => first ??= SuperExtensions.ContextForRun(c)))
        {
            InstanceStore = store
        };
        app.Extensions.Add(Robot(_project.FullName));
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Unloaded = _ => unloaded.TrySetResult();
        app.Aborted = e => { idle.TrySetException(e.Reason); unloaded.TrySetException(e.Reason); };
        app.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        app.Unload(Timeout);
        await unloaded.Task.WaitAsync(Timeout);

        var resumed = await Start("resume", store.Export(app.Id), app.Id.ToString());
        Assert.Equal((first!.TraceId, 2, first.SegmentId), (resumed.TraceId, resumed.Segment, resumed.Previous));
        Assert.Equal(["Step:Executing", "Step:Closed"], resumed.Events);
    }

    private async Task<Report> Start(string mode, string input, params string[] more)
    {
        var lines = await SinkProcessTests.RunChild(["--executor", mode, _project.FullName, .. more], input);
        return JsonSerializer.Deserialize<Report>(Assert.Single(lines, line => line.StartsWith('{')))!;
    }

    private void Run(Activity root)
    {
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(Robot(_project.FullName));
        invoker.Invoke(Timeout);
    }

    private static IExecutorRuntime Robot(string project)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var robot = (RecordingExecutorRuntime)runtime;
        robot.JobInformation = FakeJobInformation.Create(project);
        robot.Settings = new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.AllowedExtensionTypes] = typeof(RecordingExtension).FullName!
        });
        return runtime;
    }

    private static Sequence Suspending(Action<ActivityContext> see) => new()
    {
        Activities = { new SuperInitialize(), new Use(see), new WaitForSignal(), new WriteMessage { DisplayName = "Step" }, new Use(see) }
    };

    /// <summary>The other process.</summary>
    internal static async Task<int> Run(string[] args)
    {
        var input = await Console.In.ReadToEndAsync();
        Report report = new(null, 0, null, null, null, []);
        void See(ActivityContext context)
        {
            if (SuperExtensions.ContextForRun(context) is not { } run) return;
            var events = SuperExtensions.ForRun(context).OfType<RecordingExtension>().SelectMany(item => item.Events);
            report = new(run.TraceId, run.Segment, run.SegmentId, run.PreviousSegmentId, run.Trace.Parent?.SpanId,
                events.Select(item => $"{item.Name}:{item.State}").ToArray());
        }

        if (args[0] == "isolated")
        {
            var status = new Variable<SuperStatus>("status");
            var child = new DynamicActivity
            {
                Properties = { new DynamicActivityProperty { Name = TraceArgument, Type = typeof(InArgument<string>) } },
                Implementation = () => new Sequence
                {
                    Variables = { status },
                    // Any activity of a package that uses Super Extensions does. This one only reads.
                    Activities = { new WriteMessage { DisplayName = "Step" }, new GetSuperStatus { Status = new(status) }, new Use(See) }
                }
            };
            var arguments = JsonSerializer.Deserialize<Dictionary<string, string?>>(input)!;
            var invoker = new WorkflowInvoker(child);
            invoker.Extensions.Add(Robot(args[1]));
            invoker.Invoke(arguments.ToDictionary(pair => pair.Key, pair => (object)pair.Value!), Timeout);
        }
        else
        {
            var id = Guid.Parse(args[2]);
            var store = new MemoryInstanceStore();
            store.Import(id, input);
            var app = new WorkflowApplication(Suspending(See)) { InstanceStore = store };
            app.Extensions.Add(Robot(args[1]));
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            app.Unloaded = _ => done.TrySetResult();
            app.Aborted = e => done.TrySetException(e.Reason);
            app.Load(id, Timeout);
            app.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout);
            await done.Task.WaitAsync(Timeout);
        }
        Console.WriteLine(JsonSerializer.Serialize(report));
        return 0;
    }

    private sealed class Use(Action<ActivityContext> action) : CodeActivity
    {
        public InArgument<string>? Text { get; set; }
        internal Action<string>? Seen { get; init; }

        protected override void Execute(CodeActivityContext context)
        {
            action(context);
            Seen?.Invoke(Text!.Get(context));
        }
    }
}
