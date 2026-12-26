using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Reflection;
using BenchmarkDotNet.Attributes;
using Super.Extensions;

namespace Super.Benchmarks;

[MemoryDiagnoser]
public class DispatchBenchmarks
{
    [Params(false, true)]
    public bool Capture { get; set; }

    private RecordPair _records = null!;
    private Observer _observer = null!;
    private ExtensionDispatchTrackingParticipant _dispatcher = null!;
    private Action<TrackingRecord, TimeSpan> _track = null!;
    private long _pairs;

    [GlobalSetup]
    public void Setup()
    {
        _records = RecordPair.Create();
        _observer = new Observer();
        _dispatcher = new ExtensionDispatchTrackingParticipant(_records.Root, Capture,
            ExtensionRegistry.ForHost([_observer]));
        _track = RecordPair.Bind<Action<TrackingRecord, TimeSpan>>(_dispatcher, "Track");
        _pairs = 0;
        // Warm the definition map, capture policy, timing storage and run context.
        Dispatch();
        Verify();
    }

    [Benchmark(OperationsPerInvoke = 2)]
    public void Dispatch()
    {
        _track(_records.Start, TimeSpan.Zero);
        _track(_records.Close, TimeSpan.Zero);
        _pairs++;
    }

    [GlobalCleanup]
    public void Verify()
    {
        // Track isolates failures. A broken fixture can otherwise look like a speedup.
        if (_dispatcher.Failures.DispatcherFailures != 0 || _dispatcher.Failures.Snapshot().Count != 0 ||
            _dispatcher.Timings.Count != 0 || _observer.Starts != _pairs || _observer.Closes != _pairs ||
            _observer.Start.State != ActivityStates.Executing || _observer.Close.State != ActivityStates.Closed)
            throw new InvalidOperationException("Each record pair must deliver two successful callbacks.");
        RecordPair.CheckInput(_observer.Start.Arguments, Capture);
        RecordPair.CheckInput(_observer.Close.Arguments, Capture);
    }

    private sealed class Observer : IActivityExtension
    {
        public string Name => "Dispatch probe";
        public bool AppliesTo(Activity activity) => true;
        internal long Starts, Closes;
        internal ExtensionExecutionContext Start = null!, Close = null!;

        public void OnActivityStarted(ExtensionExecutionContext context)
        {
            if (Starts++ == 0) Start = context;
        }

        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            if (Closes++ == 0) Close = context;
        }
    }
}

[MemoryDiagnoser]
public class ArgumentCaptureBenchmarks
{
    private RecordPair _records = null!;
    private ExtensionDispatchTrackingParticipant _dispatcher = null!;
    private delegate IReadOnlyDictionary<string, object?> Read(ActivityStateRecord record, Activity step, CapturePolicy policy,
        ActivitySettings settings);
    private Read _read = null!;
    private ActivitySettings _settings = null!;

    [GlobalSetup]
    public void Setup()
    {
        _records = RecordPair.Create();
        _dispatcher = new ExtensionDispatchTrackingParticipant(_records.Root, captureArguments: true);
        _read = RecordPair.Bind<Read>(_dispatcher, "ReadArguments");
        // The dispatcher looks these up once per record, also without capture.
        _settings = _dispatcher.Policy.Rules.For(_records.Step).SafeFor(_dispatcher.Policy.Redaction);
        Verify();
    }

    [Benchmark]
    public IReadOnlyDictionary<string, object?> CaptureInput() =>
        _read(_records.Close, _records.Step, _dispatcher.Policy, _settings);

    [GlobalCleanup]
    public void Verify()
    {
        RecordPair.CheckInput(CaptureInput(), capture: true);
        if (_dispatcher.Failures.DispatcherFailures != 0)
            throw new InvalidOperationException("The dispatcher failed to capture an input.");
    }
}

internal sealed record RecordPair(Activity Root, Activity Step, ActivityStateRecord Start, ActivityStateRecord Close)
{
    private const string Input = "Sample";

    internal static RecordPair Create()
    {
        // A synthetic ActivityInfo has no workflow environment. Retain the real
        // child records so ReadArguments can materialize fresh values on every call.
        var step = new InputStep { DisplayName = "Measured step", Text = Input };
        var root = new Sequence { Activities = { step } };
        var records = new Recorder
        {
            TrackingProfile = new TrackingProfile
            {
                Queries = { new ActivityStateQuery { ActivityName = step.DisplayName, States = { "*" } } }
            }
        };
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(records);
        invoker.Invoke(TimeSpan.FromSeconds(10));
        if (records.Pair is not [{ State: ActivityStates.Executing } start, { State: ActivityStates.Closed } close] ||
            start.Activity.Id != step.Id || start.Activity.InstanceId != close.Activity.InstanceId)
            throw new InvalidOperationException("Expected one real child start and close.");
        return new(root, step, start, close);
    }

    // Bind once outside measurement. Do not box parameters or allocate an array per record.
    internal static T Bind<T>(ExtensionDispatchTrackingParticipant dispatcher, string method) where T : Delegate =>
        (dispatcher.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(dispatcher.GetType().FullName, method)).CreateDelegate<T>(dispatcher);

    internal static void CheckInput(IReadOnlyDictionary<string, object?> arguments, bool capture)
    {
        if (capture ? arguments.Count != 1 || arguments[nameof(InputStep.Text)] is not Input : arguments.Count != 0)
            throw new InvalidOperationException("The benchmark did not exercise the requested capture mode.");
    }

    private sealed class InputStep : CodeActivity
    {
        public InArgument<string> Text { get; set; } = new();
        protected override void Execute(CodeActivityContext context) { }
    }

    private sealed class Recorder : TrackingParticipant
    {
        internal List<ActivityStateRecord> Pair { get; } = [];
        protected override void Track(TrackingRecord record, TimeSpan timeout) => Pair.Add((ActivityStateRecord)record);
    }
}
