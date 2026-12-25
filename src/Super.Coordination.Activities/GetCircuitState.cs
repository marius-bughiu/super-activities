using System.Activities;
using System.ComponentModel;

namespace Super.Coordination.Activities;

/// <summary>
/// Tells whether a circuit is open without changing it. The answer can be outdated at once, so call the
/// dependency inside a Circuit Breaker Scope all the same.
/// </summary>
[DisplayName(Name)]
[Description("Tells whether a circuit is open, for example before a long preparation.")]
public sealed class GetCircuitState : CircuitActivity
{
    internal const string StateDescription = "Closed lets every body run, Open lets none. Half-open means that the break is over and one job may test the dependency.";
    internal const string RetryAfterDescription = "Time until a job may enter again. Zero when the circuit is closed or a test can start now.";
    private const string Name = "Get Circuit State";

    /// <summary>Creates a Get Circuit State activity.</summary>
    public GetCircuitState() => DisplayName = Name;

    /// <summary>Closed, open or half-open. A circuit that no job has used is closed.</summary>
    [Description(StateDescription)]
    public OutArgument<CircuitState> State { get; set; } = new();

    /// <summary>Time until a job may enter again. Zero when the circuit is closed or a test can start now.</summary>
    [Description(RetryAfterDescription)]
    public OutArgument<TimeSpan> RetryAfter { get; set; } = new();

    private protected override Circuit? Change(Circuit circuit) => null;

    private protected override void Finish(AsyncCodeActivityContext context, LeaseTarget target, Circuit before, long now)
    {
        State.Set(context, before.GetState(now));
        RetryAfter.Set(context, before.GetRetryAfter(now));
    }
}
