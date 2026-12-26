using System.Activities.Tracking;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Super.Extensions;

// Only the companion recorder can request this extra work. No live exception,
// data dictionary, source paths or workflow objects cross the callback boundary.
internal interface IFaultEvidenceConsumer
{
    FaultDetailOptions? FaultDetails { get; }
}

internal sealed record FaultDetailOptions(bool Messages, bool Stack);
internal sealed record FaultFrame(string DefinitionId, string? InstanceId, string DisplayName,
    string ActivityType, string? IdRef);
internal sealed record FaultCause(string Type, string? Message, string[] Stack, int? Parent);
// Only an opaque identity, never the exception. Privacy follows the exception
// if a handler wraps it. Save state belongs to one source occurrence.
internal sealed class FaultIdentity
{
    internal bool Restricted { get; set; }
}
internal sealed class FaultKey(FaultIdentity identity, int sensitiveValueCount)
{
    internal FaultIdentity Identity { get; } = identity;
    internal int SensitiveValueCount { get; } = sensitiveValueCount;
    internal bool Saved { get; set; }
}
internal sealed record FaultEvidence(FaultKey Key, DateTime Time, string Status,
    List<FaultFrame> Path, List<FaultCause> Causes, bool Truncated);

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    private ConditionalWeakTable<Exception, FaultIdentity>? _faultKeys;
    internal FaultEvidence? CurrentFault { get; private set; }

    // In a Catch, propagation has usually arrived but the handler hasn't yet
    // completed. Never select an unrelated exception from a parallel branch.
    internal FaultEvidence? PendingEvidence(Exception? error)
    {
        if (_faults is not { Count: > 0 }) return null;
        if (error == null) return _faults.Count == 1 ? _faults.Values.First().Evidence : null;
        if (_faultKeys == null || !_faultKeys.TryGetValue(error, out var key)) return null;
        FaultEvidence? result = null;
        foreach (var pending in _faults.Values)
        {
            if (pending.Evidence?.Key.Identity != key) continue;
            if (result != null) return null;
            result = pending.Evidence;
        }
        return result;
    }

    private FaultEvidence? CaptureEvidence(ActivityInfo source, Exception error, ExceptionInfo first, DateTime time,
        int sensitiveValueCount)
    {
        try
        {
            foreach (var extension in Extensions)
                if (extension is IFaultEvidenceConsumer consumer && !Skip(extension) && consumer.FaultDetails is { } options)
                    return DescribeFault(source, error, first, time, options, sensitiveValueCount);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "Could not collect additional failure details.");
        }
        return null;
    }

    private FaultEvidence DescribeFault(ActivityInfo source, Exception error, ExceptionInfo first, DateTime time,
        FaultDetailOptions options, int sensitiveValueCount)
    {
        var keys = _faultKeys ??= new();
        var identity = keys.GetValue(error, static _ => new FaultIdentity());
        var key = new FaultKey(identity, sensitiveValueCount);
        var map = EnsureMap();
        if (!map.TryGetValue(source.Id, out var definition) || FaultDefinition(source.Id) == null)
        {
            identity.Restricted = true;
            return new(key, time, definition.Activity == null ? "unavailable" : "suppressed", [], [], false);
        }

        var redaction = Policy.Redaction;
        bool truncated = false;
        string? Limit(string? text)
        {
            if (text != null && Configuration != null) text = Configuration.Scrub(text);
            if (text == null || text.Length <= 512 && ValueRedaction.OriginalLength(text) == null) return text;
            truncated = true;
            return text.Length <= 512 ? text : text[..(char.IsHighSurrogate(text[511]) ? 511 : 512)];
        }
        string Label(string text) => Limit(redaction.Redact(text)) ?? ValueRedaction.RedactedValue;

        // Walk the actual definition tree, keeping the innermost 64 entries.
        // An ancestor definition ID cannot identify a loop's live iteration.
        var path = new List<FaultFrame>();
        string? id = source.Id;
        while (id != null && map.TryGetValue(id, out var frame))
        {
            if (path.Count == 64) { truncated = true; break; }
            var activity = frame.Activity;
            if (SettingsFor(frame).ShouldEmit(ActivityStates.Faulted))
            {
                var design = ActivityIdentity.IdRef(activity);
                // A shortened or filtered ID cannot name the original breakpoint.
                if (design != null && Limit(redaction.Redact(design)) != design) design = null;
                path.Add(new(id, id == source.Id ? source.InstanceId : null,
                    Label(activity.DisplayName), Label(activity.GetType().FullName ?? activity.GetType().Name),
                    design));
            }
            id = frame.ParentId;
        }
        path.Reverse();

        identity.Restricted |= SuppressesCapture(definition.Activity) || Policy.Excludes(definition.Activity);
        bool showMessage = options.Messages && !redaction.IsSensitiveName("ExceptionMessage");
        bool showStack = options.Stack && !redaction.IsSensitiveName("StackTrace");
        var causes = new List<FaultCause>();
        var pending = new Queue<(Exception Error, int? Parent, bool Restricted)>();
        pending.Enqueue((error, null, identity.Restricted));
        while (pending.TryDequeue(out var item))
        {
            var current = item.Error;
            var type = current.GetType();
            var origin = keys.GetValue(current, static _ => new FaultIdentity());
            origin.Restricted |= item.Restricted || redaction.IsSensitiveType(type);
            bool visible = !origin.Restricted;
            string? message = null;
            // Reuse the original filtered getter result. AggregateException.Message
            // also concatenates inner messages, including ones we may have withheld.
            if (visible && showMessage && current is not AggregateException)
            {
                try { message = Limit(item.Parent == null ? first.Message : redaction.TryWrite(current.Message)); }
                catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { truncated = true; }
            }
            var stack = new List<string>();
            if (visible && showStack)
            {
                try
                {
                    var trace = new StackTrace(current, fNeedFileInfo: false);
                    if (trace.FrameCount > 32) truncated = true;
                    for (int i = 0; i < Math.Min(32, trace.FrameCount); i++)
                        if (trace.GetFrame(i)?.GetMethod() is { } method)
                            stack.Add(Label(method.DeclaringType?.FullName + "." + method.Name));
                }
                catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { truncated = true; }
            }

            int parent = causes.Count;
            causes.Add(new(Label(type.FullName ?? type.Name), message, stack.ToArray(), item.Parent));
            if (current is AggregateException group)
            {
                foreach (var child in group.InnerExceptions)
                    if (!AddChild(child)) break;
            }
            else if (current.InnerException is { } inner) AddChild(inner);

            bool AddChild(Exception child)
            {
                if (pending.Count + causes.Count >= 8) { truncated = true; return false; }
                pending.Enqueue((child, parent, !visible));
                return true;
            }
        }
        return new(key, time, "available", path, causes, truncated);
    }
}
