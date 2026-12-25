using System.Activities;
using System.Activities.Tracking;
using System.Runtime.CompilerServices;
using Super.Extensions;
using Super.Governance.Activities;

[assembly: SuperExtension(typeof(AiUsageExtension))]

namespace Super.Governance.Activities;

/// <summary>
/// Counts the AI calls of a run and enforces its budgets. The counts are estimates and not billing data. Volume and
/// level settings do not change them.
/// </summary>
public sealed class AiUsageExtension : IStaticActivityFilter, IAiUsageSource
{
    private readonly AiUsageSettings _settings;
    // A coded run creates its activities as it goes and drops them again.
    private readonly ConditionalWeakTable<Activity, AiEntry> _entries = new();

    /// <summary>Read the lists and budgets of this binding.</summary>
    public AiUsageExtension() : this(AiUsageSettings.Read(SuperExtensions.CurrentSettings)) { }

    internal AiUsageExtension(AiUsageSettings settings) => _settings = settings;

    /// <inheritdoc />
    public string Name => "AiUsage";

    /// <summary>The counter never keeps or sends an argument.</summary>
    public bool CapturesArguments => false;

    /// <inheritdoc />
    public bool AppliesTo(Activity activity)
    {
        if (_settings.Catalog.Find(activity) is not { } entry) return false;
        _entries.AddOrUpdate(activity, entry);
        return true;
    }

    /// <inheritdoc />
    public void OnActivityStarted(ExtensionExecutionContext context) { }

    /// <inheritdoc />
    public void OnActivityClosed(ExtensionExecutionContext context)
    {
        // The runtime also ends activities that it scheduled and never ran. A failed call can still have cost something.
        if (context.NeverRan || RuntimeScope.Dispatcher is not { } owner ||
            !_entries.TryGetValue(context.Definition, out var entry)) return;
        string? host = entry.HostIn is { } url ? _settings.Catalog.HostOf(owner.PeekInput(context, url)) : null;
        bool counts = entry.HostIn != null ? host != null
            : entry.AgentIn is not { } name || _settings.Catalog.IsAgent(owner.PeekInput(context, name));
        if (counts) For(owner).Ended(owner, context, host == null ? entry : entry with { Name = host });
        else For(owner).Skipped(context.InstanceId);
    }

    void IAiUsageSource.Report(ExtensionDispatchTrackingParticipant owner, ActivityInfo step, AiCall call) =>
        For(owner).Reported(owner, step, call);

    void IAiUsageSource.EnsureBudget(ExtensionDispatchTrackingParticipant owner, string? step) =>
        For(owner).Ensure(owner, step);

    AiUsage IAiUsageSource.Read(ExtensionDispatchTrackingParticipant owner) => For(owner).Read(owner);

    string? IAiUsageSource.Save(ExtensionDispatchTrackingParticipant owner) => For(owner).Save(owner);

    void IAiUsageSource.Finish(ExtensionDispatchTrackingParticipant owner) => For(owner).Finish(owner);

    private AiUsageCounter For(ExtensionDispatchTrackingParticipant owner)
    {
        if (Volatile.Read(ref owner.AiUsageState) is AiUsageCounter counter) return counter;
        // The steps of a coded run can start in parallel.
        var created = new AiUsageCounter(_settings, owner.EarlierAiUsage);
        return Interlocked.CompareExchange(ref owner.AiUsageState, created, null) as AiUsageCounter ?? created;
    }
}
