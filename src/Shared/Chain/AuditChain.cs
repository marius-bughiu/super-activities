using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Super.Shared;

// The names and digests of the audit chain. The Audit package writes them and super audit verify checks
// them, so both compile this file. docs/audit-trail.md is the public description of the format.
internal static class AuditChain
{
    private const string Super = "io.github.marius_bughiu.super.";
    private const string Audit = Super + "audit.";
    internal const string Name = Super + "security.event", Time = Super + "security.time", RecordId = Super + "security.id";
    internal const string Outcome = Super + "security.outcome", Category = Super + "security.category_uid";
    internal const string JobKey = Super + "job.key", Workflow = Super + "workflow.instance.id", Part = Super + "run.segment";

    internal const string Id = Audit + "chain.id", Sequence = Audit + "chain.sequence";
    internal const string Previous = Audit + "chain.previous_sha256", Checkpoint = Audit + "chain.checkpoint";
    /// <summary>On the first record: the chain that the same process started before this one for the same job.</summary>
    internal const string Before = Audit + "previous_chain_id";
    internal const string ChildExecutor = Audit + "child_executor";
    internal const string LostRecords = Audit + "lost_records", End = Audit + "checkpoint.end";
    internal const string Provenance = Audit + "provenance", ProvenanceKind = Audit + "provenance_kind";

    // Events that only the chain has.
    internal const string Started = "audit.started", Gap = "audit.gap", Sealed = "audit.checkpoint";
    internal const string Fault = "activity.fault", Package = "job.provenance";

    // A file next to the chain. The record has its digest.
    private const string Evidence = Audit + "evidence.";
    internal const string EvidenceAttached = "evidence.attached", EvidenceFile = Evidence + "file";
    internal const string EvidenceSha256 = Evidence + "sha256", EvidenceBytes = Evidence + "bytes";

    // How a segment of the chain ends.
    internal const string Continued = "continued", Completed = "completed", Suspended = "suspended",
        Released = "released", Abandoned = "abandoned";

    // What a record says about its run. Records that the chain adds by itself repeat these fields.
    private static readonly HashSet<string> Envelope = new(StringComparer.Ordinal)
    {
        Super + "security.version", Super + "schema.version", Workflow, Super + "trace.id", JobKey, "service.name", "service.version",
        "host.name", "user.name", Super + "executor.pid", Super + "executor.creation_time", Super + "executor.creation_filetime",
        Super + "robot.name", Super + "folder.name", Super + "tenant.name", Super + "organization.id"
    };

    /// <summary>A record of the chain itself, for the same run as another record.</summary>
    internal static JsonObject Event(JsonObject source, string kind, string outcome, DateTime utcNow)
    {
        var record = new JsonObject
        {
            [Time] = utcNow.ToString("O", CultureInfo.InvariantCulture), [RecordId] = Guid.NewGuid(),
            [Name] = kind, [Category] = 0, [Outcome] = outcome
        };
        foreach (var (name, value) in source)
            if (Envelope.Contains(name)) record[name] = value!.DeepClone();
        return record;
    }

    /// <summary>Add the chain fields and return the line that the digest covers.</summary>
    internal static byte[] Link(JsonObject record, Guid chain, long sequence, string? previous, int checkpoint)
    {
        record[Id] = chain;
        record[Sequence] = sequence;
        if (previous != null) record[Previous] = previous;
        record[Checkpoint] = Reference(checkpoint);
        return CanonicalJson.From(record.ToJsonString());
    }

    internal static string Reference(int checkpoint) => "checkpoint-" + checkpoint.ToString("D4", CultureInfo.InvariantCulture);

    /// <summary>The digest of one line, without its line break.</summary>
    internal static string Digest(ReadOnlySpan<byte> line) => Convert.ToHexString(SHA256.HashData(line)).ToLowerInvariant();
}

/// <summary>The line after a checkpoint record. It signs the digest of that record and so every record before it.</summary>
internal sealed class CheckpointSignature
{
    // How every public key on this curve starts. The size alone also fits other curves such as secp256k1, whose signatures are no ES256.
    private static readonly byte[] P256 = Convert.FromHexString("3059301306072A8648CE3D020106082A8648CE3D030107");
    internal static bool IsP256(ECDsa key) => key.ExportSubjectPublicKeyInfo().AsSpan().StartsWith(P256);

    private const string Prefix = "io.github.marius_bughiu.super.audit.signature.";
    private const string AlgorithmField = Prefix + "algorithm", KeyField = Prefix + "key_id", TimeField = Prefix + "time",
        DigestField = Prefix + "checkpoint_sha256", ValueField = Prefix + "value", TokenField = Prefix + "timestamp_token";
    internal const string Es256 = "ES256", Ps256 = "PS256";

    internal string Algorithm { get; init; } = "";
    internal string KeyId { get; init; } = "";
    internal string Time { get; init; } = "";
    internal string CheckpointSha256 { get; init; } = "";
    internal byte[] Value { get; set; } = [];
    /// <summary>An RFC 3161 token over the SHA-256 of <see cref="Value"/>.</summary>
    internal byte[]? Token { get; set; }

    private JsonObject Fields() => new()
    {
        [AlgorithmField] = Algorithm, [DigestField] = CheckpointSha256, [KeyField] = KeyId, [TimeField] = Time
    };

    /// <summary>What the key signs: the SHA-256 of this line without the signature and the timestamp.</summary>
    internal byte[] SigningDigest() => SHA256.HashData(CanonicalJson.From(Fields().ToJsonString()));

    internal byte[] TimestampDigest() => SHA256.HashData(Value);

    internal byte[] ToLine()
    {
        var fields = Fields();
        fields[ValueField] = Convert.ToBase64String(Value);
        if (Token != null) fields[TokenField] = Convert.ToBase64String(Token);
        return CanonicalJson.From(fields.ToJsonString());
    }

    /// <summary>Read a signature line. Null for a record.</summary>
    internal static CheckpointSignature? Read(JsonObject line)
    {
        if (!line.ContainsKey(ValueField)) return null;
        string Text(string name) => line[name] is JsonValue value && value.TryGetValue(out string? text) ? text : throw new FormatException();
        if (line.Count != 5 + (line.ContainsKey(TokenField) ? 1 : 0)) throw new FormatException();
        return new()
        {
            Algorithm = Text(AlgorithmField), KeyId = Text(KeyField), Time = Text(TimeField), CheckpointSha256 = Text(DigestField),
            Value = Convert.FromBase64String(Text(ValueField)),
            Token = line.ContainsKey(TokenField) ? Convert.FromBase64String(Text(TokenField)) : null
        };
    }
}
