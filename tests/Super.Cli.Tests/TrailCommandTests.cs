using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Cli.Trail;
using Super.Extensions.Tests;
using Super.Orchestrator;
using Super.Shared;
using Xunit;

namespace Super.Cli.Tests;

public sealed class TrailCommandTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super audit ");
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly Guid _job = Guid.NewGuid();

    public TrailCommandTests()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(KeyFile, _key.ExportSubjectPublicKeyInfoPem());
    }

    public void Dispose()
    {
        _key.Dispose();
        _root.Delete(recursive: true);
    }

    private string Folder => Path.Combine(_root.FullName, "trail");
    private string KeyFile => Path.Combine(_root.FullName, "key.pem");

    /// <summary>One signed segment for each end, as the robot writes them.</summary>
    private List<string> Chain(Guid? job = null, Guid? workflow = null, int part = 1, Guid? before = null, bool bareEnd = false, Func<CheckpointSignature, CheckpointSignature>? sign = null,
        int records = 1, string? text = null, params string[] ends)
    {
        const string prefix = "io.github.marius_bughiu.super.";
        var source = new JsonObject
        {
            [prefix + "security.version"] = "1.2.0", [prefix + "schema.version"] = "1.2.0",
            [AuditChain.JobKey] = job ?? _job, [AuditChain.Workflow] = workflow ?? Guid.NewGuid()
        };
        var (id, lines, previous) = (Guid.NewGuid(), new List<string>(), (string?)null);
        long sequence = 0;
        int checkpoint = 1;
        byte[] Add(string kind, Action<JsonObject>? more = null)
        {
            var record = AuditChain.Event(source, kind, "Reported", new DateTime(2026, 3, 19, 10, 15, 30, DateTimeKind.Utc).AddSeconds(sequence));
            more?.Invoke(record);
            byte[] line = AuditChain.Link(record, id, sequence++, previous, checkpoint);
            previous = AuditChain.Digest(line);
            lines.Add(Encoding.UTF8.GetString(line));
            return line;
        }
        Add(AuditChain.Started, record =>
        {
            record[AuditChain.Part] = part;
            if (before is { } earlier) record[AuditChain.Before] = earlier;
        });
        foreach (string end in ends.Length > 0 ? ends : [AuditChain.Completed])
        {
            // A checkpoint can also be the only record of its segment.
            if (!bareEnd || end != ends[^1])
                for (int i = 0; i < records; i++) Add("business", record => { if (text != null) record[prefix + "security.label"] = text; });
            byte[] last = Add(AuditChain.Sealed, record => record[AuditChain.End] = end);
            var signature = new CheckpointSignature { Algorithm = "ES256", KeyId = "sample/1", Time = "2026-03-19T10:16:00.0000000Z", CheckpointSha256 = AuditChain.Digest(last) };
            signature.Value = _key.SignHash(signature.SigningDigest());
            lines.Add(Encoding.UTF8.GetString((sign?.Invoke(signature) ?? signature).ToLine()));
            checkpoint++;
        }
        return lines;
    }

    private void Write(string name, IEnumerable<string> lines)
    {
        string path = Path.Combine(Folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Concat(lines.Select(line => line + "\n")));
    }

    // One file for each checkpoint. The names give no order.
    private void WriteSegments(List<string> lines)
    {
        for (int start = 0, part = 9; start < lines.Count; part--)
        {
            int end = lines.FindIndex(start, line => line.Contains("audit.signature.")) + 1;
            Write($"{part}.jsonl", lines[start..end]);
            start = end;
        }
    }

    private async Task<(int Exit, string Output, string Error)> Run(string[]? more = null, Func<string[], CancellationToken, Task<JobList>>? list = null)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        int exit = await TrailCommand.RunAsync(["audit", "verify", Folder, "--key", KeyFile, .. more ?? []], output, error, default, list);
        return (exit, output.ToString(), error.ToString());
    }

    private async Task<JsonElement[]> Findings(params string[] more)
    {
        var (exit, output, error) = await Run([.. more, "--json"]);
        Assert.Empty(error);
        var result = JsonSerializer.Deserialize<JsonElement>(output);
        var findings = result.GetProperty("findings").EnumerateArray().ToArray();
        Assert.Equal(findings.Any(finding => !finding.GetProperty("note").GetBoolean()) ? 1 : 0, exit);
        Assert.Equal(exit == 0, result.GetProperty("valid").GetBoolean());
        return findings;
    }

    private static Guid Id(List<string> chain) => Guid.Parse(JsonNode.Parse(chain[0])![AuditChain.Id]!.GetValue<string>());

    private static string Kind(JsonElement finding) => finding.GetProperty("kind").GetString()!;

    [Fact]
    public async Task ACompleteTrailPassesInAnyLayoutOfFiles()
    {
        var lines = Chain(ends: [AuditChain.Continued, AuditChain.Continued, AuditChain.Completed]);
        // One object for each checkpoint, as in S3, with names in another order. One of them arrived twice.
        Write("b/00000001.jsonl", lines[..4]);
        Write("a/00000002.jsonl", lines[4..7]);
        Write("a/copy.jsonl", lines[4..7]);
        Write("00000003.jsonl", lines[7..]);
        // One blob for a whole chain.
        Write("blob.jsonl", Chain(Guid.NewGuid()));
        File.WriteAllText(Path.Combine(Folder, "notes.txt"), "not a record");
        var (exit, output, error) = await Run();
        Assert.Equal((0, "Checked 10 records in 2 chains. 0 problems." + Environment.NewLine, ""), (exit, output, error));

        // A single file works too.
        var result = new StringWriter();
        Assert.Equal(0, await TrailCommand.RunAsync(["audit", "verify", Path.Combine(Folder, "blob.jsonl"), "--key", KeyFile], result, TextWriter.Null, default));
    }

    [Fact]
    public async Task TheFirstBadRecordIsNamedWithItsPlace()
    {
        var lines = Chain(ends: [AuditChain.Continued, AuditChain.Completed]);
        string id = JsonNode.Parse(lines[0])![AuditChain.Id]!.GetValue<string>();
        lines[1] = lines[1].Replace("10:15:31", "11:15:31");
        Write("chain.jsonl", lines);
        var (exit, output, _) = await Run();
        Assert.Equal(1, exit);
        // The signature covers record 2 with the digest of the original record 1.
        Assert.StartsWith($"{Path.Combine(Folder, "chain.jsonl")}(2) problem changed chain {id} record 1: This record was changed. The signature covers record 2,", output);
        // Nothing after the first bad record can be judged.
        Assert.Contains("1 problems.", output);
    }

    // The values change and the position does not, so the line itself still looks right.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChangedValueIsNamedAtItsOwnRecord(bool single)
    {
        var original = Chain(ends: [AuditChain.Continued, AuditChain.Continued, AuditChain.Completed], bareEnd: true);
        for (int at = 0, record = 0; at < original.Count; at++)
        {
            if (original[at].Contains("audit.signature.")) continue;
            var lines = original.ToList();
            lines[at] = lines[at].Replace("2026-03-19", "2026-03-18");
            Assert.NotEqual(original[at], lines[at]);
            foreach (string file in Directory.GetFiles(Folder)) File.Delete(file);
            if (single) Write("chain.jsonl", lines);
            else WriteSegments(lines);
            var finding = Assert.Single(await Findings());
            // The signature proves every record except its own checkpoint. There it can be the signature too.
            bool checkpoint = original[at + 1].Contains("audit.signature.");
            Assert.Equal((checkpoint ? "signature" : "changed", (long)record), (Kind(finding), finding.GetProperty("sequence").GetInt64()));
            string[] place = File.ReadAllLines(finding.GetProperty("file").GetString()!);
            Assert.Equal(lines[checkpoint ? at + 1 : at], place[finding.GetProperty("line").GetInt32() - 1]);
            if (checkpoint) Assert.Contains($"This signature, record {record} or an earlier record", finding.GetProperty("message").GetString());
            record++;
        }
    }

    [Fact]
    public async Task ARecordWithAnotherPredecessorIsNamedItself()
    {
        var lines = Chain(ends: [AuditChain.Continued, AuditChain.Completed]);
        string Relinked(string line)
        {
            var record = JsonNode.Parse(line)!.AsObject();
            record[AuditChain.Previous] = AuditChain.Digest("other"u8);
            return Encoding.UTF8.GetString(CanonicalJson.From(record.ToJsonString()));
        }
        // The signature covers record 2, and that one has another digest for record 1.
        Write("chain.jsonl", [lines[0], Relinked(lines[1]), .. lines[2..]]);
        var finding = Assert.Single(await Findings());
        Assert.Equal((1, 2), (finding.GetProperty("sequence").GetInt32(), finding.GetProperty("line").GetInt32()));
        Assert.DoesNotContain("At least one", finding.GetProperty("message").GetString());
        // The first record after a signature. The one before it is safe, also while the rest has no signature yet.
        foreach (var rest in new[] { lines[5..], [] })
        {
            Write("chain.jsonl", [.. lines[..4], Relinked(lines[4]), .. rest]);
            finding = Assert.Single(await Findings());
            Assert.Equal((3, 5), (finding.GetProperty("sequence").GetInt32(), finding.GetProperty("line").GetInt32()));
            Assert.DoesNotContain("At least one", finding.GetProperty("message").GetString());
        }
    }

    // Anyone can calculate the digests again. Without a trusted signature nothing tells which record is the original.
    [Theory]
    [InlineData("none")]
    [InlineData("untrusted")]
    [InlineData("other checkpoint")]
    public async Task WithoutACertainAnswerBothRecordsAreNamed(string signature)
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var lines = Chain(sign: signature != "untrusted" ? null : value =>
        {
            value.Value = other.SignHash(value.SigningDigest());
            return value;
        });
        lines[1] = lines[1].Replace("10:15:31", "11:15:31");
        if (signature == "none") lines.RemoveAt(3);
        if (signature == "other checkpoint") lines[3] = Chain()[3];
        Write("chain.jsonl", lines);
        var finding = Assert.Single(await Findings());
        Assert.Equal(("changed", 2, 3), (Kind(finding), finding.GetProperty("sequence").GetInt32(), finding.GetProperty("line").GetInt32()));
        Assert.EndsWith($"it does not follow from record 1 in {Path.Combine(Folder, "chain.jsonl")}(2). At least one of the two was changed.", finding.GetProperty("message").GetString());
    }

    // One changed line must not move its segment, whatever its position claims and however the files are cut.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChangeInAnySegmentIsNamedAtItsPlace(bool single)
    {
        var original = Chain(ends: [AuditChain.Continued, AuditChain.Continued, AuditChain.Continued, AuditChain.Completed], bareEnd: true);
        string jobs = Jobs(1, (_job, "Successful"));
        var (sequence, position) = (new List<int?>(), 0);
        foreach (string line in original) sequence.Add(line.Contains("audit.signature.") ? null : position++);
        for (int at = 0; at < original.Count; at++)
        {
            if (sequence[at] is not { } record) continue;
            string text = original[at];
            JsonObject Edit(string name, JsonNode value)
            {
                var copy = JsonNode.Parse(text)!.AsObject();
                copy[name] = value;
                return copy;
            }
            string Line(JsonObject value) => Encoding.UTF8.GetString(CanonicalJson.From(value.ToJsonString()));
            foreach (string changed in new[]
            {
                text[..(text.Length / 2)], text.Replace("{\"", "{ \""), Line(Edit(AuditChain.Sequence, "text")), Line(Edit(AuditChain.Sequence, 5000)),
                Line(Edit(AuditChain.Sequence, 0)), Line(Edit(AuditChain.Id, Guid.NewGuid()))
            })
            {
                if (changed == text) continue;
                var lines = original.ToList();
                lines[at] = changed;
                foreach (string file in Directory.GetFiles(Folder)) File.Delete(file);
                if (single) Write("chain.jsonl", lines);
                else WriteSegments(lines);
                var findings = await Findings("--jobs", jobs);
                var finding = findings[0];
                Assert.Equal("changed", Kind(finding));
                if (findings.Length == 1) Assert.Equal(record, finding.GetProperty("sequence").GetInt64());
                // Half a line alone in its file names no chain. The rest of the chain then looks open.
                else Assert.Equal((false, position - 1, "open"), (single, record, string.Join(" ", findings[1..].Select(Kind))));
                string[] place = File.ReadAllLines(finding.GetProperty("file").GetString()!);
                Assert.Equal(changed, place[finding.GetProperty("line").GetInt32() - 1]);
            }
        }
    }

    [Fact]
    public async Task RewrittenDigestsDoNotHideAChange()
    {
        // An administrator changes a record and calculates every later digest again. Only the signature stops this.
        var original = Chain();
        var records = original[..^1].Select(line => JsonNode.Parse(line)!.AsObject()).ToArray();
        records[1][AuditChain.Time] = "2026-03-19T11:00:00.0000000Z";
        string? previous = null;
        var forged = new List<string>();
        foreach (var record in records)
        {
            if (previous != null) record[AuditChain.Previous] = previous;
            byte[] line = CanonicalJson.From(record.ToJsonString());
            previous = AuditChain.Digest(line);
            forged.Add(Encoding.UTF8.GetString(line));
        }
        Write("chain.jsonl", [.. forged, original[^1]]);
        Assert.Equal("signature", Kind(Assert.Single(await Findings())));
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signature = new CheckpointSignature { Algorithm = "ES256", KeyId = "sample/1", Time = "2026-03-19T10:16:00.0000000Z", CheckpointSha256 = previous! };
        signature.Value = attacker.SignHash(signature.SigningDigest());
        Write("chain.jsonl", [.. forged, Encoding.UTF8.GetString(signature.ToLine())]);
        Assert.Equal("signature", Kind(Assert.Single(await Findings())));
    }

    [Theory]
    [InlineData("{\"note\":1}")]
    [InlineData("not json")]
    [InlineData("[1]")]
    public async Task AForeignLineIsAProblem(string line)
    {
        Write("chain.jsonl", [.. Chain(), line]);
        var finding = Assert.Single(await Findings());
        Assert.Equal(("changed", 5), (Kind(finding), finding.GetProperty("line").GetInt32()));
        // In the middle it belongs to the chain around it.
        var lines = Chain();
        lines.Insert(1, line);
        Write("chain.jsonl", lines);
        Assert.Equal(2, Assert.Single(await Findings()).GetProperty("line").GetInt32());
    }

    [Fact]
    public async Task ACutOffFileAndASignatureWithoutRecordsAreProblems()
    {
        var lines = Chain();
        File.WriteAllText(Path.Combine(Folder, "chain.jsonl"), string.Join('\n', lines));
        Assert.Contains("cut off", Assert.Single(await Findings(), finding => Kind(finding) == "changed").GetProperty("message").GetString());
        Write("chain.jsonl", [lines[^1]]);
        Assert.Equal("changed", Kind(Assert.Single(await Findings())));
        Write("chain.jsonl", [lines[0], lines[1], lines[^1]]);
        Assert.Contains("does not follow a checkpoint", Assert.Single(await Findings()).GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("RS256", false)]
    [InlineData("none", false)]
    [InlineData("PS256", false)]
    [InlineData("ES256", true)]
    public async Task OnlyAnApprovedAlgorithmOfATrustedKeyCounts(string algorithm, bool valid)
    {
        Write("chain.jsonl", Chain(sign: signature =>
        {
            var claimed = new CheckpointSignature { Algorithm = algorithm, KeyId = "bad\u001b[31m", Time = signature.Time, CheckpointSha256 = signature.CheckpointSha256 };
            claimed.Value = _key.SignHash(claimed.SigningDigest());
            return claimed;
        }));
        var (exit, output, _) = await Run();
        Assert.Equal(valid ? 0 : 1, exit);
        Assert.DoesNotContain('\u001b', output);
    }

    [Fact]
    public async Task AnRsaKeyAndACertificateWorkToo()
    {
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=Sample", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        CheckpointSignature Sign(CheckpointSignature signature)
        {
            var other = new CheckpointSignature { Algorithm = "PS256", KeyId = "rsa/1", Time = signature.Time, CheckpointSha256 = signature.CheckpointSha256 };
            other.Value = rsa.SignHash(other.SigningDigest(), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            return other;
        }
        // Robots of one trail can sign with different keys, for example after a rotation.
        Write("first.jsonl", Chain());
        Write("second.jsonl", Chain(sign: Sign));
        Assert.Equal("signature", Kind(Assert.Single(await Findings())));
        string file = Path.Combine(_root.FullName, "certificate.pem");
        foreach (string pem in new[] { certificate.ExportCertificatePem(), rsa.ExportSubjectPublicKeyInfoPem() })
        {
            File.WriteAllText(file, pem);
            Assert.Empty(await Findings("--key", file));
        }
    }

    [Fact]
    public async Task ATimestampIsRequiredOnlyWithItsAuthority()
    {
        using var authority = new TimestampAuthority();
        string ca = Path.Combine(_root.FullName, "ca.pem");
        File.WriteAllText(ca, authority.Pem);
        Write("chain.jsonl", Chain(sign: signature =>
        {
            signature.Token = authority.Token(signature.TimestampDigest());
            return signature;
        }));
        Assert.Empty(await Findings("--timestamp-ca", ca));
        Write("other.jsonl", Chain());
        Assert.Equal("timestamp", Kind(Assert.Single(await Findings("--timestamp-ca", ca))));
        Assert.Empty(await Findings());
        Assert.Equal(2, (await Run(["--timestamp-ca", KeyFile])).Exit);
    }

    [Fact]
    public async Task ASuspendedWorkflowNeedsEveryPart()
    {
        var workflow = Guid.NewGuid();
        var second = Chain(workflow: workflow, part: 2);
        Write("2.jsonl", second);
        Assert.Equal("missing", Kind(Assert.Single(await Findings())));
        Write("1.jsonl", Chain(workflow: workflow, ends: [AuditChain.Suspended]));
        Assert.Empty(await Findings());
        // The two processes of part 1 are allowed to be one after the other in the same part.
        Write("0.jsonl", Chain(workflow: workflow, ends: [AuditChain.Released]));
        Assert.Empty(await Findings());
        File.Delete(Path.Combine(Folder, "2.jsonl"));
        Assert.Equal("open", Kind(Assert.Single(await Findings())));
    }

    [Fact]
    public async Task ARemovedChainIsMissedIfALaterOneNamesIt()
    {
        var first = Chain();
        var second = Chain(before: Id(first));
        Write("2.jsonl", second);
        string jobs = Jobs(1, (_job, "Successful"));
        var finding = Assert.Single(await Findings("--jobs", jobs));
        Assert.Equal("missing", Kind(finding));
        Assert.Contains(Id(first).ToString(), finding.GetProperty("message").GetString());
        Write("1.jsonl", first);
        Assert.Empty(await Findings("--jobs", jobs));
        // The same process ran both parts. One finding names the missing one.
        var workflow = Guid.NewGuid();
        Write("1.jsonl", Chain(workflow: workflow, part: 2, before: Guid.NewGuid()));
        File.Delete(Path.Combine(Folder, "2.jsonl"));
        Assert.Equal("missing", Kind(Assert.Single(await Findings())));
    }

    // Adds a record of an attached file to a chain and signs it again.
    private List<string> WithEvidence(string file, string content, Action<JsonObject>? change = null)
    {
        var records = Chain()[..^1].Select(line => JsonNode.Parse(line)!.AsObject()).ToList();
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        records[1][AuditChain.Name] = AuditChain.EvidenceAttached;
        records[1][AuditChain.EvidenceFile] = file;
        records[1][AuditChain.EvidenceSha256] = AuditChain.Digest(bytes);
        records[1][AuditChain.EvidenceBytes] = bytes.Length;
        change?.Invoke(records[1]);
        var (lines, previous) = (new List<string>(), (string?)null);
        foreach (var record in records)
        {
            if (previous != null) record[AuditChain.Previous] = previous;
            byte[] line = CanonicalJson.From(record.ToJsonString());
            previous = AuditChain.Digest(line);
            lines.Add(Encoding.UTF8.GetString(line));
        }
        var signature = new CheckpointSignature { Algorithm = "ES256", KeyId = "sample/1", Time = "2026-03-19T10:16:00.0000000Z", CheckpointSha256 = previous! };
        signature.Value = _key.SignHash(signature.SigningDigest());
        return [.. lines, Encoding.UTF8.GetString(signature.ToLine())];
    }

    private static string EvidenceName(char last = '2') => $"super-evidence-20260319T1015400000000Z-9c1f7a345d0e4b7b8a552f6f3a1e0c4{last}.bin";

    [Fact]
    public async Task AnAttachedFileMustBeTheOneOfItsRecord()
    {
        string file = Path.Combine(Folder, "files", EvidenceName());
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // Its content can look like a trail and is still only a file.
        File.WriteAllText(file, "{\"note\":1}\n");
        Write("a/chain.jsonl", WithEvidence(EvidenceName(), "{\"note\":1}\n"));
        var (exit, output, error) = await Run();
        Assert.Equal((0, "Checked 3 records in 1 chains. Compared 1 attached files. 0 problems." + Environment.NewLine, ""), (exit, output, error));

        // The same length, another length and a changed second copy.
        foreach (string text in new[] { "{\"note\":2}\n", "" })
        {
            File.WriteAllText(file, text);
            var changed = Assert.Single(await Findings());
            Assert.Equal(("evidence_changed", 1), (Kind(changed), changed.GetProperty("sequence").GetInt32()));
            Assert.Contains(file, changed.GetProperty("message").GetString());
        }
        File.WriteAllText(Path.Combine(Folder, EvidenceName()), "{\"note\":1}\n");
        Assert.Equal("evidence_changed", Kind(Assert.Single(await Findings())));
        File.Delete(file);
        Assert.Empty(await Findings());

        File.Delete(Path.Combine(Folder, EvidenceName()));
        Assert.Equal("evidence_missing", Kind(Assert.Single(await Findings())));
        // An auditor may have downloaded the records only. The result says so.
        (exit, output, _) = await Run(["--skip-evidence"]);
        Assert.Equal((0, true), (exit, output.Contains("1 attached files were not checked.")));
        var result = JsonSerializer.Deserialize<JsonElement>((await Run(["--skip-evidence", "--json"])).Output);
        Assert.Equal((1, false), (result.GetProperty("attached").GetInt32(), result.GetProperty("attachedChecked").GetBoolean()));
    }

    [Fact]
    public async Task ARecordThatWasChangedDoesNotAccuseItsFile()
    {
        File.WriteAllText(Path.Combine(Folder, EvidenceName()), "a");
        var lines = WithEvidence(EvidenceName(), "a");
        var changed = JsonNode.Parse(lines[1])!.AsObject();
        changed[AuditChain.EvidenceSha256] = AuditChain.Digest("b"u8);
        Write("chain.jsonl", [lines[0], Encoding.UTF8.GetString(CanonicalJson.From(changed.ToJsonString())), .. lines.Skip(2)]);
        Assert.Equal(["changed", "unknown_evidence"], (await Findings()).Select(Kind));
        // Nothing vouches for a record without a signature either.
        Write("chain.jsonl", lines[..^1]);
        Assert.Equal(["unsigned", "unknown_evidence"], (await Findings()).Select(Kind));
    }

    [Fact]
    public async Task ASingleTrailFileUsesTheFilesNextToIt()
    {
        Write("chain.jsonl", WithEvidence(EvidenceName(), "a"));
        File.WriteAllText(Path.Combine(Folder, EvidenceName()), "a");
        Assert.Equal(0, await TrailCommand.RunAsync(["audit", "verify", Path.Combine(Folder, "chain.jsonl"), "--key", KeyFile], TextWriter.Null, TextWriter.Null, default));
        File.WriteAllText(Path.Combine(Folder, EvidenceName()), "b");
        Assert.Equal(1, await TrailCommand.RunAsync(["audit", "verify", Path.Combine(Folder, "chain.jsonl"), "--key", KeyFile], TextWriter.Null, TextWriter.Null, default));
    }

    [Fact]
    public async Task ARecordCannotNameAFileOutsideOfTheFolder()
    {
        string outside = Path.Combine(_root.FullName, EvidenceName());
        File.WriteAllText(outside, "a");
        foreach (string name in new[] { "../" + EvidenceName(), outside, "\u001b[31m" })
        {
            Write("chain.jsonl", WithEvidence(name, "a"));
            var (exit, output, _) = await Run();
            Assert.Equal((1, true), (exit, output.Contains("evidence_missing")));
            Assert.DoesNotContain('\u001b', output);
        }
        // A digest that this version cannot read is never a success.
        File.WriteAllText(Path.Combine(Folder, EvidenceName()), "a");
        foreach (string field in new[] { AuditChain.EvidenceFile, AuditChain.EvidenceSha256, AuditChain.EvidenceBytes })
        {
            Write("chain.jsonl", WithEvidence(EvidenceName(), "a", record => record.Remove(field)));
            Assert.Equal("evidence_changed", Kind((await Findings())[0]));
        }
    }

    [Fact]
    public async Task AFileWithoutARecordIsANote()
    {
        Write("chain.jsonl", Chain());
        File.WriteAllText(Path.Combine(Folder, EvidenceName()), "a");
        var finding = Assert.Single(await Findings());
        Assert.Equal(("unknown_evidence", true), (Kind(finding), finding.GetProperty("note").GetBoolean()));
        // Without a line number the text has the file alone.
        Assert.Contains(EvidenceName() + " note unknown_evidence ", (await Run()).Output);
    }

    private string Jobs(long count, params (Guid Key, string State)[] jobs)
    {
        string file = Path.Combine(_root.FullName, "jobs.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new { count, jobs = jobs.Select((job, index) => new { id = 100 + index, key = job.Key, state = job.State }) }));
        return file;
    }

    [Fact]
    public async Task AJobWithoutAChainIsReported()
    {
        Write("chain.jsonl", Chain());
        var (missing, waiting, running, later) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        string file = Jobs(5, (missing, "Successful"), (_job, "Successful"), (waiting, "Pending"), (running, "Running"), (later, "Faulted"));
        var findings = await Findings("--jobs", file);
        Assert.Equal([$"Job {missing} is Successful and has no chain.", $"Job {running} is Running and has no chain.", $"Job {later} is Faulted and has no chain."],
            findings.Select(finding => finding.GetProperty("message").GetString()));
        Assert.Equal([false, true, false], findings.Select(finding => finding.GetProperty("note").GetBoolean()));
        // The first job ran before the trail was turned on.
        Assert.Single(await Findings("--jobs", file, "--from-job", "101"), finding => !finding.GetProperty("note").GetBoolean());
        // Later jobs are not in the downloaded files yet. Job 100 has no chain either way.
        Assert.Equal([$"Job {missing} is Successful and has no chain."],
            (await Findings("--jobs", file, "--to-job", "102")).Select(finding => finding.GetProperty("message").GetString()));
        Assert.Empty(await Findings("--jobs", file, "--from-job", "101", "--to-job", "101"));
        // A chain whose job is unknown is worth a look, for example at another folder.
        Assert.Equal("unknown_job", Kind(Assert.Single(await Findings("--jobs", Jobs(0)))));
    }

    [Fact]
    public async Task ALiveListWorksLikeAFileAndAPartialOneIsRefused()
    {
        Write("chain.jsonl", Chain(ends: [AuditChain.Continued]));
        string[]? received = null;
        Task<JobList> List(string[] args, CancellationToken token)
        {
            received = args;
            return Task.FromResult(new JobList(1, [new OrchestratorJob(1, _job, "Running")]));
        }
        var (exit, output, error) = await Run(["--orchestrator", "--deployment", "cloud"], List);
        Assert.Equal((0, ""), (exit, error));
        Assert.Contains("note open", output);
        Assert.Equal(["jobs", "--deployment", "cloud"], received);

        // The command itself checks the options before it connects.
        (exit, _, error) = await Run(["--orchestrator", "--unknown"]);
        Assert.Equal(2, exit);
        Assert.Contains("super jobs --help", error);
        (exit, _, error) = await Run(["--orchestrator", "--deployment", "cloud"], (_, _) => throw new HttpRequestException("withheld-canary"));
        Assert.Equal(2, exit);
        Assert.DoesNotContain("withheld-canary", error);
        File.WriteAllText(Path.Combine(_root.FullName, "jobs.json"), "[]");
        Assert.Equal(2, (await Run(["--jobs", Path.Combine(_root.FullName, "jobs.json")])).Exit);
    }

    // A list that leaves out a job would hide that its chain is missing.
    [Theory]
    [InlineData(3, 1)]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(2, 2)]
    [InlineData(1, 2)]
    public async Task AListThatIsIncompleteOrRepeatsAJobIsRefused(long count, int copies)
    {
        Write("chain.jsonl", Chain());
        var jobs = Enumerable.Repeat(new OrchestratorJob(100, _job, "Successful"), copies).ToArray();
        string file = Jobs(count, [.. jobs.Select(job => (job.Key, job.State))]);
        string expected = "The job list is incomplete or repeats a job. List the jobs again." + Environment.NewLine;
        Assert.Equal((2, "", expected), await Run(["--jobs", file]));
        // The range does not hide it.
        Assert.Equal((2, "", expected), await Run(["--jobs", file, "--to-job", "100"]));
        Assert.Equal((2, "", expected), await Run(["--orchestrator", "x"], (_, _) => Task.FromResult(new JobList(count, jobs))));
    }

    [Fact]
    public async Task ARangeWithoutAListedJobIsRefused()
    {
        Write("chain.jsonl", Chain());
        string file = Jobs(1, (_job, "Successful"));
        Assert.Empty(await Findings("--jobs", file, "--from-job", "100", "--to-job", "100"));
        foreach (string[] range in new string[][] { ["--from-job", "101"], ["--to-job", "99"] })
            Assert.Equal((2, "", "None of the listed jobs is in the range of --from-job and --to-job." + Environment.NewLine), await Run(["--jobs", file, .. range]));
    }

    [Fact]
    public async Task AFolderWithoutAccessIsNotSkipped()
    {
        Write("chain.jsonl", Chain());
        Write("closed/chain.jsonl", Chain());
        if (OperatingSystem.IsWindows()) return;
        string closed = Path.Combine(Folder, "closed");
        var mode = File.GetUnixFileMode(closed);
        File.SetUnixFileMode(closed, UnixFileMode.None);
        try
        {
            // An administrator can read it anyway.
            if (Environment.UserName == "root") return;
            var (exit, _, error) = await Run();
            Assert.Equal((2, "Cannot read one of the files. Check its location and permissions." + Environment.NewLine), (exit, error));
        }
        finally { File.SetUnixFileMode(closed, mode); }
    }

    // Only the segment with the other copy confirms this line.
    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public async Task ACopyOfALaterRecordKeepsItsNumber(int record)
    {
        var lines = Chain(ends: [AuditChain.Continued, AuditChain.Completed], records: 2);
        // Records 0 to 3 with their signature, then 4 to 6.
        string copy = lines[record + 1];
        Write("chain.jsonl", [lines[0], copy, .. lines[1..]]);
        var finding = Assert.Single(await Findings());
        Assert.Equal(("missing", record, 2), (Kind(finding), finding.GetProperty("sequence").GetInt32(), finding.GetProperty("line").GetInt32()));
        Assert.Contains($"record 1 to {record - 1} is missing", finding.GetProperty("message").GetString());
    }

    // Each chain is as large as one segment of a robot. The process has no room for the records of all of them.
    [Fact]
    public async Task TheMemoryDoesNotGrowWithTheNumberOfChains()
    {
        const int chains = 48;
        for (int i = 0; i < chains; i++) Write($"{i}.jsonl", Chain(records: 256, text: new string('x', 4000)));
        // The last record of an open chain is looked up in all other files.
        Write("open.jsonl", Chain()[..2]);
        Assert.True(Directory.GetFiles(Folder).Sum(file => new FileInfo(file).Length) > 48_000_000);
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { typeof(Program).Assembly.Location, "audit", "verify", Folder, "--key", KeyFile }
        };
        // 64 MiB for all managed objects. A quarter is enough, and the parsed records of all files need more than twice as much.
        start.Environment["DOTNET_GCHeapHardLimit"] = "0x4000000";
        using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var process = Process.Start(start)!;
        try
        {
            var (output, error) = (process.StandardOutput.ReadToEndAsync(guard.Token), process.StandardError.ReadToEndAsync(guard.Token));
            await process.WaitForExitAsync(guard.Token);
            Assert.Equal((1, ""), (process.ExitCode, await error));
            Assert.Contains($"Checked {chains * 258 + 2} records in {chains + 1} chains. 1 problems.", await output);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    // The robot closes a segment long before this. Such a file lost its signatures or comes from another tool.
    [Fact]
    public async Task ManyRecordsWithoutASignatureAreReadInParts()
    {
        var lines = Chain(records: 600, text: new string('x', 32_000));
        Write("chain.jsonl", lines);
        Assert.True(ChainFiles.Read(Path.Combine(Folder, "chain.jsonl"), default).Count() > 1);
        var (exit, output, _) = await Run();
        Assert.Equal((0, "Checked 602 records in 1 chains. 0 problems." + Environment.NewLine), (exit, output));
        Write("chain.jsonl", lines[..^1]);
        var finding = Assert.Single(await Findings());
        Assert.Equal(("unsigned", 0, 1), (Kind(finding), finding.GetProperty("sequence").GetInt32(), finding.GetProperty("line").GetInt32()));
        // The number of the line counts from the start of the file.
        lines[590] = lines[590].Replace("2026-03-19", "2026-03-18");
        Write("chain.jsonl", lines);
        finding = Assert.Single(await Findings());
        Assert.Equal(("changed", 590, 591), (Kind(finding), finding.GetProperty("sequence").GetInt32(), finding.GetProperty("line").GetInt32()));
    }

    // The order comes from a first read and the verdict from a second one. Both must see the same records.
    [Fact]
    public void AFileThatChangesDuringTheCheckIsNotAVerdict()
    {
        var lines = Chain(ends: [AuditChain.Continued, AuditChain.Completed]);
        string path = Path.Combine(Folder, "chain.jsonl");
        ChainVerifier Verify(Action change)
        {
            Write("chain.jsonl", lines[..5]);
            // A running robot writes half a line at a time.
            File.AppendAllText(path, lines[5][..20]);
            var verifier = new ChainVerifier([new TrustedKey(File.ReadAllText(KeyFile))], []);
            IEnumerable<ChainSegment> Segments()
            {
                foreach (var segment in ChainFiles.Read(path, default)) yield return segment;
                change();
            }
            verifier.Verify(Segments());
            return verifier;
        }
        // More records are normal while the job runs. They belong to the next check.
        string[] findings = [.. Verify(() => { }).Findings.Select(finding => finding.ToString())];
        Assert.Equal(findings, Verify(() => File.AppendAllText(path, lines[5][20..] + "\n")).Findings.Select(finding => finding.ToString()));
        foreach (var other in new List<string>[] { [lines[0], .. lines[2..]], [.. lines[..4], lines[4].Replace("2026-03-19", "2026-03-18"), lines[5]], [] })
            Assert.Contains("changed during the check", Assert.Throws<InvalidDataException>(() => Verify(() => Write("chain.jsonl", other))).Message);
    }

    [Fact]
    public async Task NothingToCheckIsNeverASuccess()
    {
        var (exit, output, _) = await Run();
        Assert.Equal((1, "No audit chain was found." + Environment.NewLine), (exit, output));
    }

    [Fact]
    public async Task InputsThatCannotBeReadAreNotAVerdict()
    {
        Write("chain.jsonl", Chain());
        string privateKey = Path.Combine(_root.FullName, "private.pem");
        File.WriteAllText(privateKey, _key.ExportPkcs8PrivateKeyPem());
        var (exit, _, error) = await Run(["--key", privateKey]);
        Assert.Equal(2, exit);
        Assert.StartsWith("Use the public key.", error);
        File.WriteAllText(privateKey, "text");
        Assert.Equal(2, (await Run(["--key", privateKey])).Exit);
        using var weak = RSA.Create(1024);
        File.WriteAllText(privateKey, weak.ExportSubjectPublicKeyInfoPem());
        Assert.Equal(2, (await Run(["--key", privateKey])).Exit);
        Assert.Equal(2, (await Run(["--key", Path.Combine(_root.FullName, "missing.pem")])).Exit);
        Assert.Equal(2, await TrailCommand.RunAsync(["audit", "verify", Path.Combine(_root.FullName, "missing"), "--key", KeyFile], TextWriter.Null, new StringWriter(), default));
        Assert.Equal(2, await TrailCommand.RunAsync(["audit", "verify", Folder, "--key", KeyFile], TextWriter.Null, new StringWriter(), new CancellationToken(true)));
    }

    [Theory]
    [InlineData("audit")]
    [InlineData("audit", "sign")]
    [InlineData("audit", "verify", "folder")]
    [InlineData("audit", "verify", "--key", "file")]
    [InlineData("audit", "verify", "folder", "--key")]
    [InlineData("audit", "verify", "folder", "--key", "file", "--from-job", "1")]
    [InlineData("audit", "verify", "folder", "--key", "file", "--to-job", "1")]
    [InlineData("audit", "verify", "folder", "--key", "file", "--jobs", "a", "--to-job", "x")]
    [InlineData("audit", "verify", "folder", "--key", "file", "--jobs", "a", "--from-job", "200", "--to-job", "100")]
    [InlineData("audit", "verify", "folder", "--key", "file", "--to-job", "0", "--from-job", "1", "--orchestrator", "x")]
    [InlineData("audit", "verify", "folder", "--key", "file", "--jobs", "a", "--orchestrator", "x")]
    [InlineData("audit", "verify", "folder", "--key", "file", "--orchestrator")]
    [InlineData("audit", "verify", "folder", "--key", "file", "--unknown")]
    public async Task AWrongCommandShowsTheUsage(params string[] args)
    {
        var error = new StringWriter();
        Assert.Equal(2, await TrailCommand.RunAsync(args, TextWriter.Null, error, default));
        Assert.StartsWith("super audit verify", error.ToString());
    }

    [Fact]
    public async Task HelpIsASuccess()
    {
        var output = new StringWriter();
        Assert.Equal(0, await TrailCommand.RunAsync(["audit", "--help"], output, TextWriter.Null, default));
        Assert.StartsWith("super audit verify", output.ToString());
    }
}
