using System.Activities;
using System.Activities.Tracking;
using System.Text.Json;

namespace Super.Extensions;

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    /// <summary>A bound sink takes spans and the caller records the trace.</summary>
    internal bool BuildsSpans => _spans != null;

    /// <summary>A sink would take spans, but the caller decided not to record this trace.</summary>
    internal bool CallerSkipsTrace => _spans == null && _spanSinks.Length > 0 && _metadata?.Trace.Sampled == false;

    /// <summary>
    /// Change a span from a running activity. The text is filtered now, and the change happens as soon as the record
    /// of the activity shows its place in the tree. A failure here never reaches the workflow.
    /// </summary>
    internal void RequestSpan(Activity activity, string instance, SpanInput input)
    {
        if (_spans == null || !Ready || !EnsureMap().TryGetValue(activity.Id, out var definition)) return;
        using var scope = new RuntimeScope(_runtime, _settings, dispatcher: this);
        try
        {
            // The level of a container applies to its span. A step has none, so its level applies to the request.
            if (activity is ISpanStep && !SettingsFor(definition).ShouldEmit(input.Error == null ? ActivityStates.Closed : ActivityStates.Faulted)) return;
            if (Filter(input, hidden: Policy.HidesText(activity) || InExcludedContainer(activity)) is { } request)
                _spans.Request(instance, request);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { Failures.RecordDispatcherFailure("custom span", ex); }
    }

    // A hidden activity can still give a span its kind and an exception its type, like the span of a failed activity.
    private SpanRequest? Filter(SpanInput input, bool hidden)
    {
        var redaction = Policy.Redaction;
        if (input.Error is { } error)
        {
            var type = error.GetType();
            var identity = (_faultKeys ??= new()).GetValue(error, static _ => new FaultIdentity());
            string? message = null;
            // An aggregate repeats the messages of its inner exceptions, which can come from a private step.
            if (!hidden && error is not AggregateException && !redaction.IsSensitiveType(type) && !redaction.IsSensitiveName("ExceptionMessage"))
            {
                try { message = redaction.TryWrite(error.Message) is { } text ? Scrub(text) : null; }
                catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
            }
            var fault = new SpanFault(type.FullName ?? type.Name, KindOf(type), DateTime.UtcNow, Message: message);
            return new(null, default, [], new("exception", fault.Time, [new(TelemetryConventions.FaultKind, fault.Kind.ToString())], fault),
                input.Failed ? fault.Type : null, input.OnRoot) { Origin = identity };
        }

        var attributes = hidden ? [] : CustomAttributes.Filter(input.Attributes, redaction, Scrub);
        var label = hidden || string.IsNullOrWhiteSpace(input.Name) ? null : redaction.RedactEventName(input.Name);
        if (label != null) label = Scrub(label);
        if (!input.IsEvent) return new(label, input.Kind, attributes, OnRoot: input.OnRoot);
        return label == null ? null : new(null, default, [], new(label, DateTime.UtcNow, attributes), OnRoot: input.OnRoot);

        // Names and values that need no argument capture still must not contain a resolved credential.
        string Scrub(string text) => Configuration?.Scrub(text, credentialsOnly: true) ?? text;
    }

    // The workflow asked for this span by name, so only an unreadable policy or the activity rules can hide it.
    private bool SelectsSpan(Activity activity, string type, bool root, int depth, TimeSpan? duration, bool faulted) =>
        activity is ISpanScope ? !Policy.Volume.Invalid : Policy.Volume.Allows(type, root, depth, duration, faulted);

    /// <summary>
    /// Text for the saved workflow. The next part continues the open spans under the same names. The state of the
    /// workflow holds each of these activities anyway, so the text needs no limit of its own.
    /// </summary>
    private string? SaveSpanNames()
    {
        var names = _spans?.OpenNames().ToDictionary(static span => span.Instance, static span => new SavedSpan(span.Name, span.Kind));
        return names is { Count: > 0 } ? JsonSerializer.Serialize(names) : null;
    }

    internal void RestoreSpanNames(string? saved)
    {
        if (_spans == null || saved == null) return;
        try
        {
            // Another version or another policy can have written this text.
            foreach (var (instance, span) in JsonSerializer.Deserialize<Dictionary<string, SavedSpan>>(saved)!)
                if (Enum.IsDefined(span.Kind))
                    _spans.Request(instance, new(span.Name == null ? null : Policy.Redaction.RedactEventName(span.Name), span.Kind, []));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NullReferenceException) { }
    }

    // Without a name the span has the display name of the activity, which the definition still has.
    private sealed record SavedSpan(string? Name, SpanKind Kind);
}
