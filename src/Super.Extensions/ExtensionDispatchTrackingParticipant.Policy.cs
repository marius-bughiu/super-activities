using System.Diagnostics;
using Super.Shared;

namespace Super.Extensions;

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    // A policy names few types and settings. A larger number would only repeat the same mistake.
    private const int MaxGaps = 16;
    private const string UnattachedReason = "attach_failed";

    /// <summary>
    /// Report once for each workflow what is wrong with the operator's policy: that it was rejected or could not be
    /// read, and every part that this run cannot apply. Call it when the registry is final.
    /// </summary>
    /// <param name="run">The settings of the run.</param>
    /// <param name="instanceId">The workflow.</param>
    /// <param name="unattached">The run could not attach. Then the policy as a whole does not apply.</param>
    internal void AnnouncePolicy(RunConfiguration run, Guid instanceId, bool unattached = false)
    {
        var policy = run.Central;
        // After a failure, a later attempt can still find out more.
        bool news = !policy.Announced;
        if (!unattached && !policy.FirstAnnouncement()) return;
        (string? Subject, string Reason)[] gaps = !unattached ? Gaps(run, policy).ToArray() : policy.Rules != null ? [(null, UnattachedReason)] : [];
        if (gaps.Length > 0 && !unattached)
            DiagnosticLog.Write(run.Runtime, "SUPER-D037", $"Parts of the policy {policy.Rules!.Stamp.Id} version " +
                $"{policy.Rules.Stamp.Version} do not apply to this run: " +
                string.Join(", ", gaps.Take(MaxGaps).Select(static gap => $"{gap.Subject} ({gap.Reason})")) + ".", TraceEventType.Warning);
        if (policy.Kind == null && gaps.Length == 0) return;
        _announcing = true;
        using var scope = new RuntimeScope(_runtime, _settings, dispatcher: this);
        try
        {
            var context = ContextFor(instanceId);
            void Send(string kind, string? reason, string? subject = null)
            {
                var record = new SecurityRecord(this, context, DateTime.UtcNow, kind, "Reported");
                record.Describe(policy, reason, subject, unattached);
                Offer(context, record, required: false);
            }
            if (policy.Kind is { } problem && news) Send(problem, policy.Reason);
            foreach (var (subject, reason) in gaps.Take(MaxGaps)) Send(CentralPolicy.GapKind, reason, subject);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "Could not prepare a policy event.");
        }
        finally { _announcing = false; }
    }

    private IEnumerable<(string? Subject, string Reason)> Gaps(RunConfiguration run, CentralPolicy policy)
    {
        if (policy.Rules is not { } rules) yield break;
        // The names come from a signed document, but its author can still paste anything.
        foreach (var problem in rules.Problems.Where(static problem => problem.Gap))
            yield return (MachineConfiguration.ValidKey(problem.Name) ? problem.Name : "invalid_name",
                PolicySetting.Find(problem.Name) == null ? "unknown_setting" : "invalid_value");
        foreach (var type in policy.Required.OrderBy(static type => type, StringComparer.Ordinal))
        {
            var extension = Extensions.FirstOrDefault(item => ExtensionDiscovery.ImplementationType(item).FullName == type);
            if (run.TurnsOff(type)) yield return (type, "extension_disabled");
            else if (extension == null) yield return (type, "extension_missing");
            else if (!IsActive(ExtensionDiscovery.Unwrap(extension))) yield return (type, "extension_inactive");
        }
    }

    /// <summary>Whether an extension that is on takes the records of this run.</summary>
    internal bool HasRecordSink => Extensions.Any(item =>
        ExtensionDiscovery.Unwrap(item) is IRunRecordSink sink && !Skip(item) && IsActive(sink));

    private bool IsActive(object extension)
    {
        try
        {
            return extension switch
            {
                // A sink without a destination has no name.
                ISinkExtension sink => sink.SinkName != null,
                ISecurityRecordSink sink => sink.IsActive(this),
                IRunSummarySource source => source.Summarizes,
                _ => true
            };
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return false; }
    }
}
