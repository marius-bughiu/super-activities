using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Super.Shared;

namespace Super.Cli.Trail;

/// <summary>One finding. A note does not make the check fail.</summary>
internal sealed record ChainFinding(string Kind, string Message, Guid? Chain = null, long? Sequence = null,
    string? File = null, int? Line = null, bool Note = false);

/// <summary>A file that a record of a chain names.</summary>
internal sealed record AttachedFile(Guid Chain, long? Sequence, string File, int Line, string? Name, string? Sha256, long? Bytes);

/// <summary>What one chain is, after its lines were checked.</summary>
internal sealed class ChainSummary
{
    internal Guid Id { get; init; }
    internal Guid? Job { get; set; }
    internal Guid? Workflow { get; set; }
    internal long Part { get; set; } = 1;
    /// <summary>The chain that its process started before this one for the same job.</summary>
    internal Guid? Before { get; set; }
    internal string Started { get; set; } = "";
    internal long Records { get; set; }
    /// <summary>How many records from the start a valid signature covers, as far as the chain was checked.</summary>
    internal long Signed { get; set; }
    /// <summary>How the last signed checkpoint ended the chain. Null without one.</summary>
    internal string? End { get; set; }
    /// <summary>Whether a finding already says why the end of the chain cannot be judged.</summary>
    internal bool Broken { get; set; }
}

/// <summary>Checks chains against public keys that the caller trusts. It needs no access to the robot or to the signing key.</summary>
internal sealed class ChainVerifier(IReadOnlyList<TrustedKey> keys, X509Certificate2Collection timestampRoots)
{
    private const string Ongoing = "The chain has no final checkpoint. The job is still running, its process ended early or the end is missing.";
    internal List<ChainFinding> Findings { get; } = [];
    internal List<ChainSummary> Chains { get; } = [];
    /// <summary>The attached files that signed records name.</summary>
    internal List<AttachedFile> Attached { get; } = [];

    // The digests that a later line or a signature repeats. A line with such a digest is as the robot wrote it,
    // as far as a single change goes, so its position can order the files and tell a missing line from a changed one.
    // This set has only the lines that another segment confirms. Most are confirmed by their own.
    private readonly HashSet<string> _confirmed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> _ends = new(StringComparer.Ordinal);

    /// <summary>
    /// What the order of the segments needs. A trail can be much larger than the memory, so its records stay in
    /// their files and each segment is read again when its turn comes.
    /// </summary>
    private sealed class Entry
    {
        internal ChainPlace Place { get; }
        internal string Key { get; }
        internal bool Signed { get; }
        internal int Line { get; }
        internal string? Problem { get; }
        /// <summary>The records up to the first one that the segment confirms by itself.</summary>
        internal List<(string Digest, Guid? Id, long? Sequence, bool Confirmed)> Start { get; } = [];
        internal string? Previous { get; }
        internal string Last { get; } = "";
        internal long? FirstSequence { get; }
        // The first readable value of any line.
        internal Guid? Id { get; }
        internal long? Sequence { get; }
        internal Guid? Job { get; }
        internal Guid? Workflow { get; }

        internal Entry(ChainSegment segment)
        {
            (Place, Key, Signed, Line) = (segment.Place, segment.Key, segment.Signature != null, segment.Signature?.Number ?? 0);
            if (segment.Records.Count == 0) return;
            var first = segment.First;
            (Line, Problem, Previous, Last) = (first.Number, first.Problem, first.Text(AuditChain.Previous), segment.Last.Digest);
            FirstSequence = first.Long(AuditChain.Sequence);
            foreach (var line in segment.Records)
            {
                var id = line.Id(AuditChain.Id);
                var sequence = line.Long(AuditChain.Sequence);
                bool confirmed = segment.Named.Contains(line.Digest);
                // A log of something else has no chain fields. Do not keep a digest for each of its lines.
                if ((confirmed || line.HasChainFields) && (Start.Count == 0 || !Start[^1].Confirmed)) Start.Add((line.Digest, id, sequence, confirmed));
                Id ??= id;
                Sequence ??= sequence;
                Job ??= line.Id(AuditChain.JobKey);
                Workflow ??= line.Id(AuditChain.Workflow);
            }
        }
    }

    internal void Verify(IEnumerable<ChainSegment> segments, CancellationToken token = default)
    {
        var all = new List<Entry>();
        var (open, named) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        foreach (var segment in segments)
        {
            open.UnionWith(segment.Records.Where(line => line.HasChainFields && !segment.Named.Contains(line.Digest)).Select(line => line.Digest));
            named.UnionWith(segment.Named.Except(segment.Records.Select(line => line.Digest)));
            if (segment.Records.Count > 0 && segment.Last.Id(AuditChain.Id) is { } id) _ends.TryAdd(segment.Last.Digest, id);
            all.Add(new(segment));
        }
        _confirmed.UnionWith(open.Where(named.Contains));
        open.ExceptWith(_confirmed);
        // Another copy of a line can still confirm the rest. Finding it takes one more read of every file. Only a trail
        // with an open chain or with changes needs that.
        if (open.Count > 0)
            foreach (var entry in all) _confirmed.UnionWith(ChainFiles.Load(entry.Place, entry.Key, token).Named.Where(open.Contains));
        var files = all.Where(entry => entry.Last.Length > 0).GroupBy(entry => entry.Place.File)
            .ToDictionary(file => file.Key, file => file.Select(Id).FirstOrDefault(value => value != null));
        var groups = new Dictionary<Guid, List<Entry>>();
        foreach (var segment in all)
        {
            if (segment.Last.Length == 0)
            {
                Findings.Add(new("changed", "A signature has no records before it.", File: segment.Place.File, Line: segment.Line));
                continue;
            }
            // Any line can carry the first problem. A signed segment without a readable line belongs to the chain of its file.
            var id = Id(segment) ?? (segment.Signed ? files[segment.Place.File] : null);
            if (id is not { } chain)
            {
                Findings.Add(new("changed", $"Not part of a chain: {segment.Problem ?? "the record has no chain fields"}.", File: segment.Place.File, Line: segment.Line));
                continue;
            }
            if (!groups.TryGetValue(chain, out var list)) groups.Add(chain, list = []);
            list.Add(segment);
        }
        foreach (var (id, list) in groups.OrderBy(group => group.Key))
        {
            var chain = new ChainSummary { Id = id };
            Chains.Add(chain);
            chain.Broken = !Check(chain, Order(list), token);
            // A changed record can name another digest, and the file would look like the changed one.
            Attached.RemoveAll(file => file.Chain == id && file.Sequence >= chain.Signed);
            // A bad first record must not make its job look like one without a chain.
            chain.Job ??= list.Select(segment => segment.Job).FirstOrDefault(value => value != null);
            chain.Workflow ??= list.Select(segment => segment.Workflow).FirstOrDefault(value => value != null);
        }
        CheckEarlier();
        CheckParts();
    }

    private bool Confirmed(ChainSegment segment, ChainLine line) => line.Problem == null &&
        (segment.Named.Contains(line.Digest) || _confirmed.Contains(line.Digest));

    private (Guid? Id, long? Sequence) FirstConfirmed(Entry segment)
    {
        foreach (var (digest, id, sequence, confirmed) in segment.Start)
            if (confirmed || _confirmed.Contains(digest)) return (id, sequence);
        return default;
    }

    // A checkpoint can be alone in its segment, so nothing in it is confirmed. The record that it names then decides.
    private Guid? Id(Entry segment) => FirstConfirmed(segment).Id ??
        (segment.Previous is { } before && _ends.TryGetValue(before, out var chain) ? chain : (Guid?)null) ?? segment.Id;

    // A file can lie under any name, so the order comes from the records. One changed line must not move its segment.
    private List<Entry> Order(List<Entry> segments)
    {
        long? Position(Entry segment) => FirstConfirmed(segment).Sequence ?? (segment.Signed ? null : segment.Sequence);
        var placed = segments.Select(segment => (Segment: segment, At: Position(segment))).ToLookup(item => item.At != null);
        var ordered = placed[true].OrderBy(item => item.At).ThenBy(item => !item.Segment.Signed).ToList();
        // Nothing confirms a line of these, for example a checkpoint alone in its file. Each one is bad for sure. Put it
        // after the segment that it names, or else after the one before it in its file.
        foreach (var (segment, _) in placed[false])
        {
            int before = ordered.FindIndex(item => item.Segment.Last == segment.Previous);
            if (before < 0) before = ordered.FindLastIndex(item => item.Segment.Place.File == segment.Place.File && item.Segment.Line < segment.Line);
            if (before < 0) before = ordered.FindLastIndex(item => item.At < (segment.FirstSequence ?? long.MaxValue));
            ordered.Insert(before + 1, (segment, before < 0 ? null : ordered[before].At));
        }
        return [.. ordered.Select(item => item.Segment)];
    }

    // Report the first bad record of a chain and stop there. Nothing after it can be trusted.
    private bool Check(ChainSummary chain, List<Entry> segments, CancellationToken token)
    {
        var id = chain.Id;
        long next = 0;
        ChainLine? before = null, unsigned = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in segments)
        {
            var segment = ChainFiles.Load(entry.Place, entry.Key, token);
            // A repeated upload gives the same segment twice.
            if (!seen.Add(entry.Key))
            {
                if (segment.Signature != null && !CheckSignature(id, segment)) return false;
                continue;
            }
            for (int i = 0; i < segment.Records.Count; i++)
            {
                var line = segment.Records[i];
                if (line.Problem != null || line.Id(AuditChain.Id) != id || line.Long(AuditChain.Sequence) != next || line.Text(AuditChain.Previous) != before?.Digest)
                {
                    // At the start of a segment, a signature can already cover the record before it.
                    Report(id, segment, i, next, before, signed: i == 0 && unsigned == null);
                    return false;
                }
                before = line;
                next++;
                chain.Records++;
                Describe(chain, line);
            }
            var last = segment.Last;
            if (segment.Signature == null)
            {
                unsigned ??= segment.First;
                continue;
            }
            if (last.Text(AuditChain.Name) != AuditChain.Sealed)
            {
                Add("changed", "The signature does not follow a checkpoint record.", id, segment.Signature, next - 1);
                return false;
            }
            if (!CheckSignature(id, segment)) return false;
            // A valid signature covers every record before it, whichever file holds them.
            unsigned = null;
            chain.Signed = next;
            chain.End = last.Text(AuditChain.End);
        }
        if (unsigned == null) return true;
        Add("unsigned", "No signed checkpoint covers the chain from this record on. Anyone with access to the file could have changed it.",
            id, unsigned, unsigned.Long(AuditChain.Sequence));
        return false;
    }

    // Say what is wrong with the first line that does not fit, and which record it is.
    private void Report(Guid id, ChainSegment segment, int index, long next, ChainLine? before, bool signed)
    {
        var line = segment.Records[index];
        long? sequence = line.Long(AuditChain.Sequence);
        string unlinked = "it does not follow from the record before it";
        // This line is in its place and only its digest of the one before is wrong. Either of the two was changed.
        if (before != null && !signed && line.Problem == null && line.Id(AuditChain.Id) == id && sequence == next)
        {
            if (Covered(segment, index))
            {
                Add("changed", $"This record was changed. The signature covers record {next}, which has another digest for it.", id, before, next - 1);
                return;
            }
            // If the signature covers the next line, that one has another digest for this line. Otherwise nothing tells which one was changed.
            if (!Covered(segment, index + 1)) unlinked = $"it does not follow from record {next - 1} in {before.File}({before.Number}). At least one of the two was changed";
        }
        // Nothing follows the last line of an open chain that could confirm it.
        bool sound = line.Id(AuditChain.Id) == id && sequence != null && (Confirmed(segment, line) ||
            segment.Signature == null && line == segment.Last && line.Text(AuditChain.Previous) != before?.Digest);
        long position = next;
        if (sound) position = sequence!.Value;
        else
        {
            // A changed line cannot say where it belongs. The next confirmed line of its segment can.
            int after = segment.Records.FindIndex(index + 1, other => Confirmed(segment, other) && other.Id(AuditChain.Id) == id);
            if (after > 0) position = Math.Max(next, (segment.Records[after].Long(AuditChain.Sequence) ?? 0) - (after - index));
        }
        string problem = position > next ? $"record {next}{(position - 1 > next ? $" to {position - 1}" : "")} is missing before it"
            : line.Problem ?? (line.Id(AuditChain.Id) != id ? "it belongs to another chain"
            : sequence != next ? $"record {next} was expected here" : unlinked);
        Add(position > next ? "missing" : "changed", $"The chain is broken at this record: {problem}.", id, line, position);
    }

    // Whether a trusted signature proves that this line is as the robot wrote it.
    private bool Covered(ChainSegment segment, int index)
    {
        var lines = segment.Records;
        if (index >= lines.Count || segment.Signature?.Signature is not { } signature || signature.CheckpointSha256 != segment.Last.Digest ||
            !keys.Any(key => key.Verifies(signature))) return false;
        for (int i = index + 1; i < lines.Count; i++)
            if (lines[i].Text(AuditChain.Previous) != lines[i - 1].Digest) return false;
        return true;
    }

    private void Describe(ChainSummary chain, ChainLine line)
    {
        if (chain.Records == 1)
        {
            (chain.Job, chain.Workflow) = (line.Id(AuditChain.JobKey), line.Id(AuditChain.Workflow));
            chain.Before = line.Id(AuditChain.Before);
            (chain.Part, chain.Started) = (line.Long(AuditChain.Part) ?? 1, line.Text(AuditChain.Time) ?? "");
        }
        if (line.Text(AuditChain.Name) == AuditChain.EvidenceAttached)
            Attached.Add(new(chain.Id, line.Long(AuditChain.Sequence), line.File, line.Number, line.Text(AuditChain.EvidenceFile),
                line.Text(AuditChain.EvidenceSha256), line.Long(AuditChain.EvidenceBytes)));
        if (line.Text(AuditChain.Name) == AuditChain.Gap)
            Add("gap", $"The robot lost {line.Long(AuditChain.LostRecords)} records here.", chain.Id, line, line.Long(AuditChain.Sequence));
    }

    private bool CheckSignature(Guid id, ChainSegment segment)
    {
        var (line, signature, last) = (segment.Signature!, segment.Signature!.Signature!, segment.Records[^1]);
        long? sequence = last.Long(AuditChain.Sequence);
        if (signature.CheckpointSha256 != last.Digest)
        {
            Add("signature", $"The signature belongs to another checkpoint. This signature, record {sequence} or an earlier record since the last valid signature was changed.", id, line, sequence);
            return false;
        }
        if (!keys.Any(key => key.Verifies(signature)))
        {
            Add("signature", $"No trusted key made this signature. It names {Printable(signature.KeyId)}.", id, line, sequence);
            return false;
        }
        if (timestampRoots.Count == 0) return true;
        string? problem = signature.Token == null ? "The signature has no timestamp." : Stamp(signature);
        if (problem != null) Add("timestamp", problem, id, line, sequence);
        return true;
    }

    // The authority confirms that the signature existed at its time. The clock of the robot cannot.
    private string? Stamp(CheckpointSignature signature)
    {
        const string invalid = "The timestamp is not valid for this signature or its authority is not trusted.";
        try
        {
            if (!Rfc3161TimestampToken.TryDecode(signature.Token, out var token, out int read) || read != signature.Token!.Length ||
                !token.VerifySignatureForHash(signature.TimestampDigest(), HashAlgorithmName.SHA256, out var signer) || signer == null) return invalid;
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.AddRange(timestampRoots);
            chain.ChainPolicy.ExtraStore.AddRange(token.AsSignedCms().Certificates);
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.8"));
            // Without this, a certificate that is not here can send a request to the address in the one before it.
            chain.ChainPolicy.DisableCertificateDownloads = true;
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            // The certificate must have been valid when it signed, not today.
            chain.ChainPolicy.VerificationTime = token.TokenInfo.Timestamp.UtcDateTime;
            return chain.Build(signer) ? null : invalid;
        }
        catch (CryptographicException) { return invalid; }
    }

    // Each chain names the one before it in the same process and job. The latest one has nothing that names it.
    private void CheckEarlier()
    {
        var known = Chains.Select(chain => chain.Id).ToHashSet();
        foreach (var chain in Chains.Where(chain => chain.Before is { } before && !known.Contains(before)))
            Findings.Add(new("missing", $"Chain {chain.Before:D}, which the same process started before this one, is not here. " +
                "It was removed or lost, or its files still wait on the robot.", chain.Id));
    }

    // A chain covers one part of a workflow in one process. The parts of a suspended job must all be there.
    private void CheckParts()
    {
        var known = Chains.Select(chain => chain.Id).ToHashSet();
        foreach (var chain in Chains.Where(chain => chain is { Workflow: null, Broken: false } && chain.End != AuditChain.Completed))
            Findings.Add(new("open", Ongoing, chain.Id));
        foreach (var workflow in Chains.Where(chain => chain.Workflow != null).GroupBy(chain => chain.Workflow))
        {
            var parts = workflow.OrderBy(chain => chain.Part).ThenBy(chain => chain.Started, StringComparer.Ordinal).ToArray();
            for (int i = 0; i < parts.Length; i++)
            {
                var (chain, before) = (parts[i], i == 0 ? 0 : parts[i - 1].Part);
                // One finding is enough if the missing part was in the same process.
                if (chain.Part > before + 1 && (chain.Before is not { } earlier || known.Contains(earlier)))
                    Findings.Add(new("missing", $"Part {before + 1} of the suspended workflow has no chain.", chain.Id));
                bool last = i == parts.Length - 1;
                if (chain.Broken) continue;
                if (chain.End is null or AuditChain.Continued || last && chain.End == AuditChain.Released)
                    Findings.Add(new("open", Ongoing, chain.Id));
                else if (chain.End == AuditChain.Abandoned)
                    Findings.Add(new("abandoned", "The process ended without a final checkpoint. A later run signed what it had left on the disk.", chain.Id));
                else if (last && chain.End == AuditChain.Suspended)
                    Findings.Add(new("open", "The workflow was suspended and no chain continues it.", chain.Id));
            }
        }
    }

    /// <summary>Compare the chains with a list of jobs.</summary>
    internal void Reconcile(IReadOnlyDictionary<Guid, string> jobs)
    {
        var known = Chains.Where(chain => chain.Job != null).ToLookup(chain => chain.Job!.Value);
        foreach (var (job, state) in jobs)
        {
            // A job that never started has nothing to record.
            if (state != "Pending" && !known.Contains(job))
                Findings.Add(new("no_chain", $"Job {job:D} is {state} and has no chain.", Note: IsActive(state)));
        }
        foreach (var job in known.Where(job => !jobs.ContainsKey(job.Key)))
            Findings.Add(new("unknown_job", $"Job {job.Key:D} has a chain and is not among the compared jobs.", job.First().Id, Note: true));
        // A chain without an end is normal while its job is active.
        var byId = Chains.ToLookup(chain => chain.Id);
        for (int i = 0; i < Findings.Count; i++)
            if (Findings[i] is { Kind: "open", Chain: { } id } open && byId[id].First().Job is { } job && IsActive(jobs.GetValueOrDefault(job)))
                Findings[i] = open with { Note = true };
    }

    /// <summary>
    /// Compare the attached files with their records. A record names a file and never a place, so a changed one cannot make
    /// this read a file outside of the folder.
    /// </summary>
    internal void CheckAttached(IEnumerable<string> files, CancellationToken token)
    {
        var found = files.ToLookup(Path.GetFileName, StringComparer.Ordinal);
        foreach (var file in Attached)
        {
            void Report(string kind, string message) => Findings.Add(new(kind, message, file.Chain, file.Sequence, file.File, file.Line));
            string name = Printable(file.Name ?? "");
            if (file.Name == null || file.Sha256 == null) Report("evidence_changed", "The record names no file or no digest that this version can check.");
            else if (!found.Contains(file.Name)) Report("evidence_missing", $"The attached file {name} is not here. It was removed or not downloaded, or it still waits on the robot.");
            // Every copy counts. A reader could open any of them.
            else foreach (string path in found[file.Name].Where(path => !Matches(path, file, token)))
                Report("evidence_changed", $"The attached file {path} is not the one that the record describes.");
        }
        var known = Attached.Select(file => file.Name).ToHashSet(StringComparer.Ordinal);
        foreach (string path in found.Where(group => !known.Contains(group.Key)).SelectMany(group => group))
            Findings.Add(new("unknown_evidence", "No checked record names this attached file.", File: path, Note: true));
    }

    private static bool Matches(string path, AttachedFile expected, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
        if (stream.Length != expected.Bytes) return false;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        for (int count; (count = stream.Read(buffer)) > 0;)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, count);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant() == expected.Sha256;
    }

    // The first segment of such a job can still wait on the robot.
    private static bool IsActive(string? state) =>
        state is "Running" or "Resumed" or "Resuming" or "Suspended" or "Suspending" or "Stopping" or "Terminating";

    private void Add(string kind, string message, Guid? chain, ChainLine line, long? sequence = null) =>
        Findings.Add(new(kind, message, chain, sequence, line.File, line.Number));

    // A changed file must not write control characters to the terminal.
    private static string Printable(string text) => new([.. text.Take(200).Select(c => char.IsControl(c) ? '?' : c)]);
}

/// <summary>A key that the caller trusts, from a PEM public key or certificate.</summary>
internal sealed class TrustedKey
{
    private readonly ECDsa? _ec;
    private readonly RSA? _rsa;

    internal TrustedKey(string pem)
    {
        try
        {
            if (pem.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
            {
                using var certificate = X509Certificate2.CreateFromPem(pem);
                (_ec, _rsa) = (certificate.GetECDsaPublicKey(), certificate.GetRSAPublicKey());
            }
            else
            {
                // Refuse a private key. Nobody who only checks a chain should have one.
                if (pem.Contains("PRIVATE KEY", StringComparison.Ordinal)) throw new InvalidDataException("Use the public key. Keep the private key where it is.");
                var parsed = System.Security.Cryptography.PemEncoding.Find(pem);
                byte[] info = Convert.FromBase64String(pem[parsed.Base64Data]);
                _ec = Try(ECDsa.Create(), info);
                if (_ec == null) _rsa = Try(RSA.Create(), info);
            }
        }
        // macOS does not support every curve.
        catch (Exception ex) when (ex is ArgumentException or CryptographicException or FormatException or PlatformNotSupportedException) { }
        if (!(_ec != null && CheckpointSignature.IsP256(_ec)) && _rsa is not { KeySize: >= 2048 })
            throw new InvalidDataException("Supply a PEM file with a P-256 or RSA public key or certificate, with at least 2048 bits for RSA.");
    }

    private static T? Try<T>(T key, byte[] info) where T : AsymmetricAlgorithm
    {
        try
        {
            key.ImportSubjectPublicKeyInfo(info, out _);
            return key;
        }
        catch (CryptographicException)
        {
            key.Dispose();
            return null;
        }
    }

    // The key decides which algorithm is acceptable. The file only says which one it claims.
    internal bool Verifies(CheckpointSignature signature) => signature.Algorithm switch
    {
        CheckpointSignature.Es256 => _ec?.VerifyHash(signature.SigningDigest(), signature.Value) == true,
        CheckpointSignature.Ps256 => _rsa?.VerifyHash(signature.SigningDigest(), signature.Value, HashAlgorithmName.SHA256, RSASignaturePadding.Pss) == true,
        _ => false
    };
}
