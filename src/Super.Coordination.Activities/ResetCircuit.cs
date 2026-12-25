using System.Activities;
using System.ComponentModel;
using System.Diagnostics;

namespace Super.Coordination.Activities;

/// <summary>Closes a circuit and forgets its failures, for example when somebody has repaired the dependency.</summary>
[DisplayName(Name)]
[Description("Closes a circuit for all jobs and forgets its failures.")]
public sealed class ResetCircuit : CircuitActivity
{
    internal const string WasOpenDescription = "True when the circuit was open or half-open.";
    private const string Name = "Reset Circuit";

    /// <summary>Creates a Reset Circuit activity.</summary>
    public ResetCircuit() => DisplayName = Name;

    /// <summary>True when the circuit was open or half-open.</summary>
    [Description(WasOpenDescription)]
    public OutArgument<bool> WasOpen { get; set; } = new();

    private protected override Circuit? Change(Circuit circuit) =>
        circuit.OpenUntil == 0 && circuit.Failures.Length == 0 ? null : Circuit.Closed;

    private protected override void Finish(AsyncCodeActivityContext context, LeaseTarget target, Circuit before, long now)
    {
        var open = before.OpenUntil != 0;
        WasOpen.Set(context, open);
        if (!open) return;
        CoordinationDiagnostics.Log(context, TraceEventType.Information, $"{DisplayName} closed {target}.");
        CoordinationDiagnostics.Shared.Changed(target, "closed");
    }
}
