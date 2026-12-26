using System.Activities.Tracking;
using System.Text.Json.Nodes;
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

    internal const string EvidenceSealed = "evidence.sealed", EvidenceAttached = "evidence.attached";
    internal const string Evidence = TelemetrySchema.Prefix + "audit.evidence.";

    internal void DescribeEvidence(Guid id, string label, string? controlId)
    {
        _fields[Evidence + "id"] = id;
        Text(Evidence + "label", label);
        Text(Evidence + "control_id", controlId);
    }

    /// <summary>
    /// Add a keyed hash for each value and never the value itself. A plain hash of an amount or of a yes would only take
    /// a few guesses. Returns whether every value has a hash.
    /// </summary>
    internal bool SealValues(IReadOnlyCollection<KeyValuePair<string, object?>> inputs, IReadOnlyCollection<KeyValuePair<string, object?>> outputs)
    {
        using var scope = PolicyScope();
        int hashed = 0;
        void Add(string field, IReadOnlyCollection<KeyValuePair<string, object?>> values)
        {
            if (values.Count == 0) return;
            var hashes = new JsonObject();
            foreach (var (name, value) in values)
            {
                // Nothing and an empty text have the same hash. A mark for them would tell the value.
                string? hash = Policy.ExcludeName(name) ? null : value is null or "" ? Policy.Fingerprint("") : Policy.FingerprintValue(value);
                hashes[name] = hash;
                if (hash != null) hashed++;
            }
            _fields[Evidence + field] = hashes.ToJsonString();
        }

        Add("inputs", inputs);
        Add("outputs", outputs);
        bool complete = hashed == inputs.Count + outputs.Count;
        _fields[Evidence + "hash_state"] = Policy.Fingerprint("") == null ? "no_key" : complete ? "keyed" : "partial";
        if (hashed > 0) _fields[Evidence + "redaction_id"] = Policy.Id;
        return complete;
    }

    /// <param name="stored">Name of the file in the storage.</param>
    /// <param name="name">Name that the file had in the workflow.</param>
    /// <param name="sha256">Digest of the stored bytes.</param>
    /// <param name="bytes">Their number.</param>
    /// <param name="contentType">Media type that the workflow gave to it.</param>
    internal void AttachFile(string stored, string name, string sha256, long bytes, string? contentType)
    {
        _fields[Evidence + "file"] = stored;
        Text(Evidence + "file_name", name);
        _fields[Evidence + "sha256"] = sha256;
        _fields[Evidence + "bytes"] = bytes;
        Text(Evidence + "content_type", contentType);
    }
}
