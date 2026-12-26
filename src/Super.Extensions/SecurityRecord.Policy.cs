using Super.Shared;
using static Super.Extensions.TelemetryConventions;

namespace Super.Extensions;

internal sealed partial class SecurityRecord
{
    private const string PolicyField = Prefix + "policy_";

    // Every record of a run names the policy that applied to it.
    private void Stamp(PolicyStamp? policy)
    {
        if (policy == null) return;
        _fields[PolicyId] = policy.Id;
        _fields[PolicyVersion] = policy.Version;
        _fields[PolicySha256] = policy.Sha256;
    }

    /// <param name="policy">What the run found.</param>
    /// <param name="reason">A fixed word.</param>
    /// <param name="subject">The setting or the extension type that a gap concerns.</param>
    /// <param name="unattached">The run goes on without Super, or fails.</param>
    internal void Describe(CentralPolicy policy, string? reason, string? subject, bool unattached = false)
    {
        _fields[PolicyField + "reason"] = reason;
        if (policy.Source != null) _fields[PolicyField + "source"] = policy.Source;
        _fields[PolicyField + "applied"] = policy.Rules == null || unattached ? "none" : policy.Kind == null ? "current" : "cached";
        _fields[PolicyField + "blocked"] = policy.Blocks || unattached && policy.FailsJob;
        // A type name or a setting key. The project's detectors must not rewrite it.
        if (subject != null) _fields[PolicyField + "subject"] = subject.Length <= MaxTextLength ? subject : subject[..MaxTextLength];
    }
}
