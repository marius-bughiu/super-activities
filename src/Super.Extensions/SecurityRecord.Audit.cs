using System.Activities.Tracking;
using static Super.Extensions.TelemetryConventions;

namespace Super.Extensions;

// Records that only the audit trail writes. The trail adds the chain fields when it links a record.
internal sealed partial class SecurityRecord
{
    internal const string ActivityFault = "activity.fault";
    internal const string ChildExecutor = TelemetrySchema.Prefix + "audit.child_executor";
    internal const string Provenance = TelemetrySchema.Prefix + "audit.provenance";
    internal const string ProvenanceKind = Provenance + "_kind";
    // Earlier versions of the schema accept no longer text in a field that they do not know.
    internal const int MaxProvenance = 4096;

    /// <summary>Say which part of the workflow follows.</summary>
    internal SecurityRecord Opening()
    {
        _fields[RunSegment] = _run.Segment;
        if (_run.IsChildExecutor is { } child) _fields[ChildExecutor] = child;
        return this;
    }

    internal SecurityRecord Fault(ActivityFaultEvent fault)
    {
        Activity(fault.FaultSource, fault.FaultSource.TypeName, duration: null);
        Failure(fault.Exception.TypeName);
        _fields[FaultHandled] = fault.Handled;
        return this;
    }

    /// <param name="kind">What the JSON holds.</param>
    /// <param name="json">JSON of the provenance session, which has filtered every text in it.</param>
    internal SecurityRecord Describe(string kind, string json)
    {
        _fields[ProvenanceKind] = kind;
        _fields[Provenance] = json;
        return this;
    }
}
