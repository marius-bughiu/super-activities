using System.Activities;
using System.Activities.Tracking;

namespace Super.Extensions;

// Implemented by the security event forwarder and the audit trail. They keep records in the operator's own
// destinations, which a project's rules for whole events must not empty. Other extensions receive them
// through IRunRecordSink.
internal interface ISecurityRecordSink
{
    /// <summary>Whether the operator turned it on for this run.</summary>
    bool Enabled { get; }

    bool TryOffer(RunContext run, SecurityRecord record);

    /// <summary>False if it is off or has no destination among those of the operator and the extensions of the run.</summary>
    bool IsActive(ExtensionDispatchTrackingParticipant owner) => true;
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
            return call.RecordOnce(() =>
            {
                var record = Describe(run, step, call);
                // This runs once for each call, also if a refused record is offered again.
                CountAiCall(step, call);
                return record;
            }, record => Offer(run, record));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "Could not prepare an AI record.");
            return false;
        }
    }

    private SecurityRecord Describe(RunContext run, ActivityInfo step, AiCall call)
    {
        var record = Locate(run, step, SecurityRecord.AiCallKind, SecurityRecord.EnvelopeOutcome(call.Outcome), out var definition);
        record.Describe(call, previews: !call.WithoutPreviews && definition != null && AllowsPreviews() &&
            !Policy.HidesText(definition) && !InExcludedContainer(definition));
        return record;
    }

    /// <summary>Start a record that names a step and its place in the workflow.</summary>
    internal SecurityRecord Locate(RunContext run, ActivityInfo step, string kind, string outcome, out Activity? definition)
    {
        var record = new SecurityRecord(this, run, DateTime.UtcNow, kind, outcome);
        bool known = EnsureMap().TryGetValue(step.Id, out var found);
        definition = known ? found.Activity : null;
        // An audit record stays when the activity rules hide its step, but without the step's name.
        record.Activity(step, definition == null ? step.TypeName : SecurityActivityMap.TypeName(definition.GetType()), duration: null,
            named: !known || !IsHidden(found));
        record.Location(PathTo(step.Id), definition == null ? null : ActivityIdentity.IdRef(definition));
        return record;
    }

    private bool Offer(RunContext run, SecurityRecord record, bool required = true, bool publish = true)
    {
        if (record.Build() is not { } item)
        {
            RunHealth.Warn("SUPER-D014", $"The {record.Kind} record above 64 KiB was withheld.");
            return false;
        }

        bool accepted = OfferSecurityRecord(run, record);
        if (publish) accepted |= TryPublishRecord(item);
        if (!accepted && required) RunHealth.Warn("SUPER-D008", "No destination accepted an AI record. Turn on the security event files or App Insights. " +
            "The event log and standard output take AI records only with their AllEvents option.");
        return accepted;
    }

    /// <summary>Whether the context belongs to this run. An extension can keep one and use it in a later run.</summary>
    internal bool Owns(ExtensionExecutionContext context) => ReferenceEquals(Volatile.Read(ref _run), context.Run);

    /// <summary>Whether an enabled extension of this run keeps security records.</summary>
    internal bool KeepsSecurityRecords => Ready && Configuration?.Disabled != true && Extensions.Any(extension =>
        ExtensionDiscovery.Unwrap(extension) is ISecurityRecordSink { Enabled: true } && !Skip(extension));

    /// <summary>Offer a record to the forwarder and the audit trail. Each works without the other.</summary>
    internal bool OfferSecurityRecord(RunContext run, SecurityRecord record)
    {
        bool accepted = false;
        foreach (var extension in Extensions)
        {
            if (ExtensionDiscovery.Unwrap(extension) is not ISecurityRecordSink { Enabled: true } sink || Skip(extension)) continue;
            try
            {
                accepted |= sink.TryOffer(run, record);
                Failures.RecordSuccess(extension, nameof(ISecurityRecordSink));
            }
            catch (Exception ex) { Failures.RecordFailure(extension, nameof(ISecurityRecordSink), null, ex); }
        }
        return accepted;
    }

    // The display names from the root to the step, without those that the activity rules hide.
    private List<string> PathTo(string id)
    {
        var names = new List<string>();
        var map = EnsureMap();
        for (string? at = id; at != null && names.Count < 64 && map.TryGetValue(at, out var definition); at = definition.ParentId)
            if (!IsHidden(definition)) names.Add(definition.Activity.DisplayName);
        names.Reverse();
        return names;
    }

    private bool IsHidden(in Definition item) => !SettingsFor(item).ShouldEmit(ActivityStates.Faulted);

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
