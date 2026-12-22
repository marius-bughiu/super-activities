using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using BenchmarkDotNet.Attributes;
using Super.Extensions;

namespace Super.Benchmarks;

// Each operation invokes the whole Sequence. Hosts reuse the cached definition and
// their registration snapshot. WorkflowInvoker creates fresh run state each time.
[MemoryDiagnoser]
public class WorkflowBenchmarks
{
    [Params(100)]
    public int Steps { get; set; } = 100;

    private WorkflowInvoker _plain = null!;
    private WorkflowInvoker _super0 = null!;
    private WorkflowInvoker _super1 = null!;
    private WorkflowInvoker _super8 = null!;
    private WorkflowInvoker _super0Capture = null!;
    private WorkflowInvoker _super1Capture = null!;
    private WorkflowInvoker _super8Capture = null!;
    private WorkflowInvoker _existing = null!;
    private WorkflowInvoker _existingSuper1 = null!;
    private WorkflowInvoker _existingSuper1Capture = null!;

    [GlobalSetup]
    public void Setup()
    {
        // Validate delivery against known defaults in this benchmark process.
        MachineConfiguration.Source = MachineConfiguration.EmptySource;
        Environment.SetEnvironmentVariable("SUPER_DISABLED", null);
        Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", null);
        foreach (var field in typeof(SuperExtensionsSettingKeys).GetFields())
            if (field.IsLiteral && field.GetRawConstantValue() is string key)
                Environment.SetEnvironmentVariable(RunConfiguration.Variable(key), null);

        var root = new Sequence();
        for (int i = 0; i < Steps; i++)
            root.Activities.Add(new Step { DisplayName = nameof(Step), Input = "sample" });

        _plain = Host(root);
        _super0 = Host(root, 0);
        _super1 = Host(root, 1);
        _super8 = Host(root, 8);
        _super0Capture = Host(root, 0, capture: true);
        _super1Capture = Host(root, 1, capture: true);
        _super8Capture = Host(root, 8, capture: true);
        _existing = Host(root, existing: true);
        _existingSuper1 = Host(root, 1, existing: true);
        _existingSuper1Capture = Host(root, 1, capture: true, existing: true);
    }

    [Benchmark(Baseline = true)] public void Plain() => _plain.Invoke();
    [Benchmark] public void Super0() => _super0.Invoke();
    [Benchmark] public void Super1() => _super1.Invoke();
    [Benchmark] public void Super8() => _super8.Invoke();
    [Benchmark] public void Super0Capture() => _super0Capture.Invoke();
    [Benchmark] public void Super1Capture() => _super1Capture.Invoke();
    [Benchmark] public void Super8Capture() => _super8Capture.Invoke();
    [Benchmark] public void Existing() => _existing.Invoke();
    [Benchmark] public void ExistingSuper1() => _existingSuper1.Invoke();
    [Benchmark] public void ExistingSuper1Capture() => _existingSuper1Capture.Invoke();

    private WorkflowInvoker Host(Sequence root, int? count = null, bool capture = false, bool existing = false)
    {
        WorkflowInvoker Register(IEnumerable<IActivityExtension> extensions, TrackingParticipant tracker)
        {
            var host = new WorkflowInvoker(root);
            if (existing) host.Extensions.Add(tracker);
            if (count.HasValue) host.UseSuperExtensions(root, extensions, capture);
            return host;
        }

        // Validate delivery separately so the measured callbacks have no counters or assertions.
        var checks = Enumerable.Range(0, count ?? 0).Select(i => new CheckingExtension(i)).ToArray();
        var participant = new CheckingParticipant();
        Register(checks, participant).Invoke();
        if (existing && participant.Records != 2 * Steps)
            throw new InvalidOperationException("The existing participant missed activity states.");
        foreach (var check in checks)
            if (check.Starts != Steps || check.Closes != Steps || check.Inputs != (capture ? Steps : 0))
                throw new InvalidOperationException($"Unexpected callback or argument counts for {check.Name}.");

        return Register(Enumerable.Range(0, count ?? 0).Select(i => new Extension(i)), new Participant());
    }

    private sealed class Step : CodeActivity
    {
        public InArgument<string> Input { get; set; } = new();
        protected override void Execute(CodeActivityContext context) { }
    }

    private class Extension(int index) : IActivityExtension
    {
        public string Name { get; } = $"NoOp{index}";
        public bool AppliesTo(Activity activity) => activity is Step;
        public virtual void OnActivityStarted(ExtensionExecutionContext context) { }
        public virtual void OnActivityClosed(ExtensionExecutionContext context) { }
    }

    private sealed class CheckingExtension(int index) : Extension(index)
    {
        public int Starts, Closes, Inputs;
        public override void OnActivityStarted(ExtensionExecutionContext context) => Starts++;
        public override void OnActivityClosed(ExtensionExecutionContext context)
        {
            Closes++;
            if (context.Arguments.TryGetValue(nameof(Step.Input), out var input) && input is "sample") Inputs++;
        }
    }

    private class Participant : TrackingParticipant
    {
        public Participant() => TrackingProfile = new TrackingProfile
        {
            Name = "Existing participant",
            ImplementationVisibility = ImplementationVisibility.All,
            Queries = { new ActivityStateQuery { States = { ActivityStates.Executing, ActivityStates.Closed } } }
        };
        protected override void Track(TrackingRecord record, TimeSpan timeout) { }
    }

    private sealed class CheckingParticipant : Participant
    {
        public int Records;
        protected override void Track(TrackingRecord record, TimeSpan timeout)
        {
            if (record is ActivityStateRecord { Activity.Name: nameof(Step) }) Records++;
        }
    }
}
