using System.Activities;
using System.Activities.Tracking;

namespace Super.Extensions;

// Implemented by the security event forwarder. It keeps records in the operator's own destinations, which a
// project's rules for whole events must not empty. Other extensions receive them through IRunRecordSink.
internal interface ISecurityRecordSink
{
    bool TryOffer(RunContext run, SecurityRecord record);
}

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    /// <summary>
    /// Offer one record of an AI call to each sink. Returns whether one accepted it. Never throws, because
    /// a missing record must not change the result of the call.
    /// </summary>
    internal bool TryRecordAiCall(Guid instanceId, ActivityInfo step, AiCall call)
    {
        if (!Ready || Configuration?.Disabled == true) return false;
        using var scope = new RuntimeScope(_runtime, _settings, dispatcher: this);
        try
        {
            var run = ContextFor(instanceId);
            return call.RecordOnce(() => Describe(run, step, call), record => Offer(run, record));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "Could not prepare an AI record.");
            return false;
        }
    }

    private SecurityRecord Describe(RunContext run, ActivityInfo step, AiCall call)
    {
        var record = new SecurityRecord(this, run, DateTime.UtcNow, SecurityRecord.AiCallKind, SecurityRecord.EnvelopeOutcome(call.Outcome));
        var definition = EnsureMap().TryGetValue(step.Id, out var found) ? found.Activity : null;
        record.Activity(step, definition == null ? step.TypeName : SecurityActivityMap.TypeName(definition.GetType()), duration: null);
        record.Location(PathTo(step.Id), definition == null ? null : ActivityIdentity.IdRef(definition));
        record.Describe(call, previews: definition != null && AllowsPreviews() &&
            !Policy.HidesText(definition) && !InExcludedContainer(definition));
        return record;
    }

    private bool Offer(RunContext run, SecurityRecord record)
    {
        if (record.Build() is not { } item)
        {
            RunHealth.Warn("SUPER-D014", "An AI record above 64 KiB was withheld.");
            return false;
        }

        bool accepted = false;
        foreach (var extension in Extensions)
        {
            if (ExtensionDiscovery.Unwrap(extension) is not ISecurityRecordSink sink || Skip(extension)) continue;
            try { accepted |= sink.TryOffer(run, record); }
            catch (Exception ex) { Failures.RecordFailure(extension, nameof(ISecurityRecordSink), null, ex); }
        }
        accepted |= TryPublishRecord(item);
        if (!accepted) RunHealth.Warn("SUPER-D008", "No destination accepted an AI record. Turn on the security event files or App Insights. " +
            "The event log and standard output take AI records only with their AllEvents option.");
        return accepted;
    }

    // The display names from the root to the step. A step that the activity rules hide keeps its name private.
    private List<string> PathTo(string id)
    {
        var names = new List<string>();
        var map = EnsureMap();
        for (string? at = id; at != null && names.Count < 64 && map.TryGetValue(at, out var definition); at = definition.ParentId)
            if (at == id || SettingsFor(definition).ShouldEmit(ActivityStates.Faulted)) names.Add(definition.Activity.DisplayName);
        names.Reverse();
        return names;
    }

    private bool AllowsPreviews()
    {
        try
        {
            var text = Configuration?.ResolveOptional(SuperExtensionsSettingKeys.AiPreviews);
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (bool.TryParse(text, out bool on)) return on;
        }
        catch (ConfigurationFailure) { }
        RunHealth.Warn("SUPER-D014", "Super could not read \"AI text previews\" and writes none.");
        return false;
    }
}
