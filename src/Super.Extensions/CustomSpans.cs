using System.Activities;

namespace Super.Extensions;

/// <summary>
/// A step that changes a span and has none of its own, unless one of its inputs failed. A published package can
/// run with a newer Extensions, so follow docs/versioning.md for changes to the types in this file.
/// </summary>
internal interface ISpanStep { }

/// <summary>
/// A container whose span the workflow asked for. The span has the name, the kind and the attributes that the
/// container requested. The volume policy cannot sample it away or filter it by type.
/// </summary>
internal interface ISpanScope { }

/// <summary>What a running activity asks for, before any filter. The meaning depends on the activity.</summary>
internal sealed record SpanInput
{
    /// <summary>Name of the span or, with <see cref="IsEvent"/>, of the event.</summary>
    internal string? Name { get; init; }
    internal SpanKind Kind { get; init; }
    internal IReadOnlyList<KeyValuePair<string, object?>> Attributes { get; init; } = [];
    /// <summary>The attributes belong to an event with this name and time.</summary>
    internal bool IsEvent { get; init; }
    /// <summary>Record an event for this exception.</summary>
    internal Exception? Error { get; init; }
    /// <summary>The span failed because of <see cref="Error"/>.</summary>
    internal bool Failed { get; init; }
    /// <summary>Change the span of the job instead of the current one.</summary>
    internal bool OnRoot { get; init; }
}

/// <summary>Finds the run whose spans an activity can change.</summary>
internal static class CustomSpans
{
    internal const string DiagnosticCode = "SUPER-D026";

    /// <summary>
    /// The dispatcher that builds the spans of this run. Null if no sink takes spans, which one warning per run
    /// explains. A disabled run and a trace that the caller does not record are silent, because both are intended.
    /// </summary>
    internal static ExtensionDispatchTrackingParticipant? DispatcherFor(ActivityContext context)
    {
        var state = SuperExtensions.StateFor(context);
        if (state.Binding?.Disabled == true) return null;
        var dispatcher = state.Binding?.Failed == true ? null : SuperExtensions.TryDispatcherFor(context);
        if (dispatcher?.BuildsSpans == true) return dispatcher;
        if (dispatcher?.CallerSkipsTrace != true && !SuperExtensions.IsTurnedOff(context) && state.Health.FirstSpanWarning())
            SuperExtensions.LogDiagnostic(context, DiagnosticCode, "No active destination takes spans, so custom spans, " +
                "attributes, events and exceptions are not recorded. Run Super Initialize first and check the settings of the span exporter.");
        return null;
    }
}
