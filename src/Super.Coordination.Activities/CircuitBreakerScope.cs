using System.Activities;
using System.ComponentModel;
using System.Diagnostics;

namespace Super.Coordination.Activities;

/// <summary>
/// Runs its body unless recent failures in any job opened the circuit. After the break one job tests the
/// dependency, and its result closes or opens the circuit for all jobs.
/// </summary>
[DisplayName(Name)]
[Description("Stops calling a dependency for a while after it failed several times in any job.")]
public sealed class CircuitBreakerScope : SharedStateScope
{
    internal const string Primitive = "circuit";
    internal const string FailureThresholdDescription = "How many failures within the failure window open the circuit, from 1 to 100. All jobs count together.";
    internal const string FailureWindowDescription = "How long a failure counts, from one second to one day.";
    internal const string BreakDurationDescription = "How long the open circuit refuses every body, from one second to one day. After that one job tests the dependency.";
    internal const string LeaseDurationDescription = "How long other jobs wait for the result of a test whose job stopped responding, from 5 seconds to 1 hour.";
    internal const string CountOnDescription = "Full names of the exceptions that count as failures, separated by commas. Includes derived types and inner exceptions. Empty counts all except cancellations, business exceptions and those of this package.";
    internal const string NeverCountOnDescription = "Full names of exceptions that never count as failures, separated by commas. It overrides Count on.";
    private const string Name = "Circuit Breaker Scope";

    /// <summary>Creates a Circuit Breaker Scope activity.</summary>
    public CircuitBreakerScope() => DisplayName = Name;

    /// <summary>Name of the dependency that all jobs share. It is case-sensitive.</summary>
    [RequiredArgument]
    [Description(SharedState.CircuitDescription)]
    public InArgument<string> Resource { get; set; } = new();

    /// <summary>How many failures within the failure window open the circuit. Defaults to five.</summary>
    [Description(FailureThresholdDescription)]
    public InArgument<int> FailureThreshold { get; set; } = 5;

    /// <summary>How long a failure counts. Defaults to one minute.</summary>
    [Description(FailureWindowDescription)]
    public InArgument<TimeSpan> FailureWindow { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>How long the open circuit refuses every body. Defaults to one minute.</summary>
    [Description(BreakDurationDescription)]
    public InArgument<TimeSpan> BreakDuration { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>How long other jobs wait for a test whose job stopped responding. Defaults to thirty seconds.</summary>
    [Description(LeaseDurationDescription)]
    public InArgument<TimeSpan> LeaseDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Full names of the exceptions that count as failures. Empty counts all except cancellations, business
    /// exceptions and those of this package.
    /// </summary>
    [Description(CountOnDescription)]
    public InArgument<string> CountOn { get; set; } = new();

    /// <summary>Full names of exceptions that never count as failures. It overrides <see cref="CountOn"/>.</summary>
    [Description(NeverCountOnDescription)]
    public InArgument<string> NeverCountOn { get; set; } = new();

    private protected override StateRun Prepare(NativeActivityContext context)
    {
        var rules = new CircuitRules(FailureThreshold.Get(context), FailureWindow.Get(context), BreakDuration.Get(context));
        if (rules.Threshold is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(FailureThreshold), "Use a threshold from 1 to 100.");
        Check(rules.Window, 1, 86400, nameof(FailureWindow));
        Check(rules.Break, 1, 86400, nameof(BreakDuration));
        var lease = LeaseDuration.Get(context);
        Check(lease, 5, 3600, nameof(LeaseDuration));
        var (countOn, neverCountOn) = (CountOn.Get(context), NeverCountOn.Get(context));
        return new CircuitRun(Open(context, Primitive, Resource.Get(context)), rules, lease, DisplayName,
            failure => FailureFilter.Counts(failure, countOn, neverCountOn));

        static void Check(TimeSpan time, int least, int most, string name)
        {
            if (time.TotalSeconds < least || time.TotalSeconds > most)
                throw new ArgumentOutOfRangeException(name, $"Use {least} to {most} seconds.");
        }
    }

    private protected override void OnEntering(NativeActivityContext context, StateRun run) => ((CircuitRun)run).ReportTest(context);

    private protected override void OnLeft(NativeActivityContext context, StateRun run)
    {
        var circuit = (CircuitRun)run;
        if (circuit.NewState == CircuitState.Open)
        {
            var reason = circuit.IsTest ? "the test failed" : circuit.Rules.Threshold == 1 ? "a body failed"
                : $"{circuit.Rules.Threshold} bodies failed within {CoordinationActivity.Seconds(circuit.Rules.Window)} s";
            CoordinationDiagnostics.Log(context, TraceEventType.Warning,
                $"{DisplayName} opened {run.Target} for {CoordinationActivity.Seconds(circuit.Rules.Break)} s, because {reason}.");
            CoordinationDiagnostics.Shared.Changed(run.Target, "open");
        }
        if (circuit.NewState == CircuitState.Closed)
        {
            CoordinationDiagnostics.Log(context, TraceEventType.Information, $"{DisplayName} closed {run.Target}, because the test succeeded.");
            CoordinationDiagnostics.Shared.Changed(run.Target, "closed");
        }
        if (circuit.Problem is not null && run.Succeeded is not null)
            CoordinationDiagnostics.Log(context, TraceEventType.Warning,
                $"{DisplayName} could not tell {run.Target} how its body ended. {circuit.Problem} Other jobs may call the dependency too early or too late.");
    }
}
