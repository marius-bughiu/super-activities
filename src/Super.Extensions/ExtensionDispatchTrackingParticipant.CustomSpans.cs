using System.Activities;
using System.Activities.Tracking;
using System.Text.Json;
using System.Text.Json.Serialization;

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
        // Names and values that need no argument capture still must not contain a resolved credential. Only the whole
        // text shows one. The rules can replace a part of it, and the length limit can cut it.
        using var scope = new RuntimeScope(_runtime, _settings, dispatcher: this, protects: true);
        try
        {
            // The level of a container applies to its span. A step has none, so its level applies to the request.
            if (activity is ISpanStep && !SettingsFor(definition).ShouldEmit(input.Error == null ? ActivityStates.Closed : ActivityStates.Faulted)) return;
            int secrets = SecretCount;
            var changed = new List<string>();
            if (Filter(input, hidden: HidesText(activity), changed) is { } request)
                _spans.Request(instance, request with { Secrets = secrets, Changed = changed });
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { Failures.RecordDispatcherFailure("custom span", ex); }
    }

    // What the redaction of a text from the workflow looks for.
    private int SecretCount => Configuration is not { } settings ? 0 : CapturingFailures ? settings.SensitiveValueCount : settings.CredentialCount;
    internal string Scrub(string text) => Configuration?.Scrub(text, credentialsOnly: !CapturingFailures) ?? text;

    /// <summary>
    /// Check a text again that waited while the run could learn a credential. The rest of a text that the rules change now
    /// could hold a part of the next one, so nothing of it stays.
    /// </summary>
    private string Recheck(string text)
    {
        string whole = Scrub(text);
        return Policy.Redaction.RedactEventName(whole) == whole ? whole : ValueRedaction.RedactedValue;
    }

    // A hidden activity can still give a span its kind and an exception its type, like the span of a failed activity.
    private SpanRequest? Filter(SpanInput input, bool hidden, List<string> changed)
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
                try
                {
                    var given = error.Message;
                    message = Note(redaction.TryWrite(given), given);
                }
                catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
            }
            var fault = new SpanFault(type.FullName ?? type.Name, KindOf(type), DateTime.UtcNow, Message: message);
            return new(null, default, [], new("exception", fault.Time, [new(TelemetryConventions.FaultKind, fault.Kind.ToString())], fault),
                input.Failed ? fault.Type : null, input.OnRoot) { Origin = identity };
        }

        var attributes = hidden ? [] : CustomAttributes.Filter(input.Attributes, redaction, changed);
        var label = hidden || string.IsNullOrWhiteSpace(input.Name) ? null : Note(redaction.RedactEventName(input.Name), input.Name);
        if (!input.IsEvent) return new(label, input.Kind, attributes, OnRoot: input.OnRoot);
        return label == null ? null : new(null, default, [], new(label, DateTime.UtcNow, attributes), OnRoot: input.OnRoot);

        string? Note(string? text, string given)
        {
            if (text != null && text != given) changed.Add(text);
            return text;
        }
    }

    // The workflow asked for this span by name, so only an unreadable policy or the activity rules can hide it.
    private bool SelectsSpan(Activity activity, string type, bool root, int depth, TimeSpan? duration, bool faulted) =>
        activity is ISpanScope ? !Policy.Volume.Invalid : Policy.Volume.Allows(type, root, depth, duration, faulted);

    private static readonly JsonSerializerOptions Saved = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    /// <summary>
    /// Text for the saved workflow. The next part continues the open spans below the same parents and under the same
    /// names. The state of the workflow holds each of these activities anyway, so the text needs no limit of its own.
    /// </summary>
    private string? SaveSpans() => _spans?.Suspend() is { Count: > 0 } open ? JsonSerializer.Serialize(open, Saved) : null;

    internal void ResumeSpans(string? saved)
    {
        if (_spans == null || saved == null) return;
        try
        {
            var open = JsonSerializer.Deserialize<Dictionary<string, SpanTree.Suspended>>(saved)!;
            int secrets = SecretCount;
            // Another version or another policy can have written this text.
            _spans.Resume(open.Where(static item => item.Value is { Activity: not null } && Enum.IsDefined(item.Value.Kind))
                .ToDictionary(static item => item.Key, item => item.Value.Name is { } name ? item.Value with { Name = Recheck(name) } : item.Value,
                    StringComparer.Ordinal), secrets);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NullReferenceException) { }
    }
}
