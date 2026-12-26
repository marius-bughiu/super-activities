using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.Statements;
using System.Activities.Validation;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Super.Audit.Activities.ViewModels;
using Super.Cli.Trail;
using Super.Extensions;
using Super.Shared;
using UiPath.Core.Activities;
using Xunit;

namespace Super.Audit.Activities.Tests;

public sealed class EvidenceTests : IDisposable
{
    private const string Field = TelemetrySchema.Prefix + "audit.evidence.";
    private const string Canary = "canary-4711";
    private readonly TrailJob _job = new();
    private readonly DirectoryInfo _files = TrailJob.TemporaryFolder();

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("SUPER_DISABLED", null);
        _job.Dispose();
        _files.Delete(recursive: true);
    }

    private void UseHmac()
    {
        _job.ProjectSettings[SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"audit-v1","mode":"hmac"}""";
        _job.ProjectSettings[SuperExtensionsSettingKeys.RedactionHmacKey] = "asset:Key";
        _job.ProjectSettings["asset:Key"] = Convert.ToBase64String(new byte[32]);
    }

    private static string Plain(string text) => $"[hmac:{Convert.ToHexString(HMACSHA256.HashData(new byte[32], Encoding.UTF8.GetBytes(text))).ToLowerInvariant()}]";

    private string Source(string name = "report.pdf", string text = "approved")
    {
        string path = Path.Combine(_files.FullName, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static AttachEvidenceFile Attach(string path) => new() { FilePath = path, Label = "Signed approval", ControlId = "FIN-012" };

    private JsonElement[] Of(string kind) => [.. _job.Records.Where(record => record.Kind() == kind)];

    // The result of a step, read by the next one.
    private static Activity Read<T>(Activity step, OutArgument<T> output, List<T> values, Action<OutArgument<T>> bind)
    {
        var result = new Variable<T>();
        bind(result);
        return new Sequence
        {
            Variables = { result },
            Activities = { step, new InvokeMethod { TargetObject = new InArgument<List<T>>(_ => values), MethodName = "Add", Parameters = { new InArgument<T>(result) } } }
        };
    }

    private static Activity Sealed(SealEvidence step, List<bool> values) => Read(step, step.Sealed!, values, value => step.Sealed = value);
    private static Activity Attached(AttachEvidenceFile step, List<bool> values) => Read(step, step.Attached!, values, value => step.Attached = value);

    private static SealEvidence Seal() => new()
    {
        Label = "Invoice total matches the order", ControlId = "FIN-012",
        Inputs = { ["Total"] = new InArgument<decimal>(_ => 1250.5m), ["Customer"] = new InArgument<string>(Canary) },
        Outputs = { ["Approved"] = new InArgument<bool>(true) }
    };

    [Fact]
    public void ASealedValueLeavesAKeyedHashAndNeverItself()
    {
        UseHmac();
        var complete = new List<bool>();
        var step = Seal();
        step.Outputs["Note"] = new InArgument<string>(_ => null!);
        step.Outputs["Comment"] = new InArgument<string>("");
        Assert.Null(_job.Run(Sealed(step, complete)));
        var record = Assert.Single(Of(SecurityRecord.EvidenceSealed));
        Assert.Equal(["Invoice total matches the order", "FIN-012", "keyed", "audit-v1", _job.Id.ToString(), "Seal Evidence"],
            new[] { Field + "label", Field + "control_id", Field + "hash_state", Field + "redaction_id", AuditChain.JobKey, TelemetryConventions.ActivityDisplayName }.Select(name => record.Text(name)));
        Assert.Equal(new() { ["Total"] = Plain("1250.5"), ["Customer"] = Plain(Canary) },
            JsonSerializer.Deserialize<Dictionary<string, string>>(record.Text(Field + "inputs")!));
        // Whether a value was empty is a part of the value too.
        Assert.Equal(new() { ["Approved"] = Plain("True"), ["Note"] = Plain(""), ["Comment"] = Plain("") },
            JsonSerializer.Deserialize<Dictionary<string, string>>(record.Text(Field + "outputs")!));
        Assert.DoesNotContain(_job.Store.Lines.Concat(_job.Messages), line => line.Contains(Canary) || line.Contains("1250.5"));
        Assert.Equal([true], complete);
        Assert.Empty(_job.Verify().Findings);
    }

    [Fact]
    public void WithoutAKeyTheRecordSaysThatTheHashesAreMissing()
    {
        var complete = new List<bool>();
        Assert.Null(_job.Run(Sealed(Seal(), complete)));
        var record = Assert.Single(Of(SecurityRecord.EvidenceSealed));
        Assert.Equal(("no_key", null, """{"Total":null,"Customer":null}"""),
            (record.Text(Field + "hash_state"), record.Text(Field + "redaction_id"), record.Text(Field + "inputs")));
        Assert.DoesNotContain(_job.Store.Lines, line => line.Contains(Canary));
        Assert.Equal([false], complete);
        Assert.Contains(_job.Messages, line => line.Contains("SUPER-D058"));

        var strict = Seal();
        strict.RequireRecord = true;
        Assert.IsType<InvalidOperationException>(_job.For(Guid.NewGuid()).Run(strict));
    }

    [Fact]
    public void AValueWithoutATextOrWithASensitiveNameHasNoHash()
    {
        UseHmac();
        var complete = new List<bool>();
        var step = new SealEvidence
        {
            Label = "Mixed", Inputs = { ["Rows"] = new InArgument<int[]>(_ => new[] { 1 }), ["Password"] = new InArgument<string>(Canary), ["Id"] = new InArgument<int>(7) }
        };
        Assert.Null(_job.Run(Sealed(step, complete)));
        var record = Assert.Single(Of(SecurityRecord.EvidenceSealed));
        Assert.Equal("partial", record.Text(Field + "hash_state"));
        Assert.Equal(new() { ["Rows"] = null, ["Password"] = null, ["Id"] = Plain("7") }, JsonSerializer.Deserialize<Dictionary<string, string?>>(record.Text(Field + "inputs")!));
        Assert.Equal([false], complete);
    }

    // Somebody with the key could test guesses with the hash of a secret. A text of this length is not searched for one.
    [Fact]
    public void AValueWithASecretOfTheWorkflowOrAVeryLongTextHasNoHash()
    {
        UseHmac();
        const string secret = "vault-canary-value";
        var complete = new List<bool>();
        var step = new SealEvidence
        {
            Label = "Command", Inputs =
            {
                ["Command"] = new InArgument<string>("tool --key " + secret), ["Order"] = new InArgument<string>("4711"),
                ["Report"] = new InArgument<string>(_ => new string('x', 1_000_001))
            }
        };
        Assert.Null(_job.Run(new Sequence { Activities = { new GetRobotCredential { AssetName = "Portal", Secret = secret }, Sealed(step, complete) } }));
        var record = Assert.Single(Of(SecurityRecord.EvidenceSealed));
        Assert.Equal("partial", record.Text(Field + "hash_state"));
        Assert.Equal(new() { ["Command"] = null, ["Order"] = Plain("4711"), ["Report"] = null },
            JsonSerializer.Deserialize<Dictionary<string, string?>>(record.Text(Field + "inputs")!));
        Assert.Equal([false], complete);
        Assert.Contains(_job.Messages, line => line.Contains("SUPER-D058"));
    }

    // The longest names and the highest number must fit into the field of every schema version.
    [Fact]
    public void TheLargestRecordIsStillValid()
    {
        UseHmac();
        var step = new SealEvidence { Label = new string('l', Evidence.MaxLabel), ControlId = new string('c', Evidence.MaxControl) };
        for (int i = 0; i < Evidence.MaxValues; i++)
        {
            string name = $"V{i:D2}".PadRight(64, 'x');
            step.Inputs[name] = new InArgument<int>(i);
            step.Outputs[name] = new InArgument<int>(i);
        }
        Assert.Null(_job.Run(step));
        Assert.Equal(Evidence.MaxValues, JsonDocument.Parse(Assert.Single(Of(SecurityRecord.EvidenceSealed)).Text(Field + "outputs")!).RootElement.EnumerateObject().Count());
    }

    [Fact]
    public void AMistakeIsFoundInTheDesigner()
    {
        // Only a step inside another one must have its required arguments.
        static int Errors(Activity step) => ActivityValidationServices.Validate(new Sequence { Activities = { step } }).Errors.Count;
        Assert.Equal(0, Errors(Seal()));
        Assert.Equal(1, Errors(new SealEvidence { Label = "Nothing" }));
        Assert.Equal(1, Errors(new SealEvidence { Label = "Name", Inputs = { ["two words"] = new InArgument<int>(1) } }));
        Assert.Equal(1, Errors(new SealEvidence { Label = "Value", Inputs = { ["Id"] = null! } }));
        var many = new SealEvidence { Label = "Many" };
        for (int i = 0; i <= Evidence.MaxValues; i++) many.Inputs["V" + i] = new InArgument<int>(i);
        Assert.Equal(1, Errors(many));
        Assert.Equal(2, Errors(new AttachEvidenceFile()));
        Assert.Equal(0, Errors(Attach("a")));
    }

    [Theory]
    [InlineData(null, "FIN-1", "application/pdf")]
    [InlineData(" ", "FIN-1", "application/pdf")]
    [InlineData("long", "FIN-1", "application/pdf")]
    [InlineData("Label", "long", "application/pdf")]
    [InlineData("Label", "FIN-1", "pdf")]
    [InlineData("Label", "FIN-1", "text/html; charset=utf-8")]
    public void AWrongTextIsAnErrorAndNotAMissingRecord(string? label, string? control, string? type)
    {
        static string Text(string? value) => value == "long" ? new string('x', 201) : value!;
        (label, control) = (Text(label), Text(control));
        var step = new AttachEvidenceFile { FilePath = Source(), Label = new InArgument<string>(_ => label!), ControlId = control, ContentType = type };
        Assert.IsType<ArgumentException>(_job.Run(step));
        Assert.Empty(Of(SecurityRecord.EvidenceAttached));
    }

    [Fact]
    public void AnAttachedFileIsStoredAndItsRecordNamesIt()
    {
        string path = Source();
        var (attached, digests) = (new List<bool>(), new List<string>());
        var step = Attach(path);
        step.ContentType = "application/pdf";
        Assert.Null(_job.Run(Read(Attached(step, attached), step.Sha256!, digests, value => step.Sha256 = value)));
        var record = Assert.Single(Of(SecurityRecord.EvidenceAttached));
        var (name, content) = Assert.Single(_job.Store.Files);
        string sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        Assert.Equal([name, "report.pdf", sha256, "8", "application/pdf", "Signed approval", "FIN-012", _job.Id.ToString()],
            new[] { "file", "file_name", "sha256", "bytes", "content_type", "label", "control_id" }.Select(field => record.Text(Field + field)).Append(record.Text(AuditChain.JobKey)));
        Assert.Contains(Guid.Parse(record.Text(Field + "id")!).ToString("N"), name);
        Assert.Equal("approved"u8.ToArray(), content);
        Assert.Equal([true], attached);
        Assert.Equal([sha256], digests);
        // Nothing stays on the machine, and the original is untouched.
        Assert.Empty(_job.Waiting);
        Assert.True(File.Exists(path));
        Assert.DoesNotContain(_job.Store.Lines, line => line.Contains(_files.Name));
    }

    // The folder has the chain and the files, as after a download.
    private string Download()
    {
        string folder = _files.CreateSubdirectory("download-" + Guid.NewGuid().ToString("N")).FullName;
        File.WriteAllText(Path.Combine(folder, "chain.jsonl"), string.Concat(_job.Store.Lines.Select(line => line + "\n")));
        foreach (var (name, content) in _job.Store.Files) File.WriteAllBytes(Path.Combine(folder, name), content);
        return folder;
    }

    private string[] Findings(string folder)
    {
        var verifier = _job.VerifyFolder(folder);
        verifier.CheckAttached(ChainFiles.Attached(folder), default);
        return [.. verifier.Findings.Select(finding => finding.Kind)];
    }

    [Fact]
    public void AnyChangeOfAStoredFileIsFound()
    {
        Assert.Null(_job.Run(new Sequence { Activities = { Attach(Source()), Attach(Source("empty.txt", "")) } }));
        string folder = Download();
        Assert.Empty(Findings(folder));
        string file = Directory.GetFiles(folder, "*.bin").Single(path => new FileInfo(path).Length > 0);
        File.WriteAllText(file, "rejected");
        Assert.Equal(["evidence_changed"], Findings(folder));
        File.WriteAllText(file, "approved again");
        Assert.Equal(["evidence_changed"], Findings(folder));
        File.Delete(file);
        Assert.Equal(["evidence_missing"], Findings(folder));
    }

    [Fact]
    public async Task AStoreThatFailsNeverStopsTheJobAndALaterRunSendsTheFile()
    {
        _job.Store.Before = _ => throw new HttpRequestException(Canary);
        var attached = new List<bool>();
        Assert.Null(_job.Run(Attached(Attach(Source()), attached), _job.Settings(flush: 1)));
        Assert.Equal([true], attached);
        Assert.Contains(_job.Messages, line => line.Contains("SUPER-D059"));
        Assert.DoesNotContain(_job.Messages, line => line.Contains(Canary));
        string waiting = Assert.Single(_job.Waiting).Name;

        _job.Store.Before = null;
        AuditTrailSettings.Source = _ => _job.Settings();
        using var stay = new ManualResetEventSlim();
        var invoker = new WorkflowInvoker(TrailJob.Initialized(new InvokeMethod { TargetObject = new InArgument<ManualResetEventSlim>(_ => stay), MethodName = "Wait" }));
        invoker.Extensions.Add(_job.For(Guid.NewGuid()).Runtime);
        var run = Task.Run(() => invoker.Invoke());
        try { await Until(() => _job.Waiting.Length == 0); }
        finally { stay.Set(); }
        await run;
        Assert.Equal(waiting, Assert.Single(_job.Store.Files).Key);
        await Until(() => _job.Spool.Length == 0);
        Assert.Empty(Findings(Download()));
    }

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 1200 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition());
    }

    [Fact]
    public void OneStoreThatFailsDoesNotKeepTheFileFromTheOther()
    {
        var (good, bad) = (new TestStore(), new TestStore { Before = _ => throw new HttpRequestException() });
        Assert.Null(_job.Run(Attach(Source()), _job.Settings(flush: 1, stores: [bad, good])));
        Assert.Single(good.Files);
        Assert.Single(_job.Waiting);
    }

    [Fact]
    public void AFullFolderNeverStopsTheJobAndLeavesNoRecord()
    {
        var attached = new List<bool>();
        string path = Source(text: new string('x', 2 * 1024 * 1024));
        Assert.Null(_job.Run(Attached(Attach(path), attached), _job.Settings(megabytes: 1)));
        Assert.Equal([false], attached);
        Assert.Empty(Of(SecurityRecord.EvidenceAttached));
        Assert.Empty(_job.Store.Files);
        Assert.Empty(_job.Waiting);
        Assert.Contains(_job.Messages, line => line.Contains("SUPER-D058"));

        var strict = Attach(path);
        strict.RequireRecord = true;
        Assert.IsType<InvalidOperationException>(_job.For(Guid.NewGuid()).Run(strict, _job.Settings(megabytes: 1)));
    }

    [Fact]
    public void AMissingFileIsAMistakeOfTheWorkflow()
    {
        Assert.IsType<FileNotFoundException>(_job.Run(Attach(Path.Combine(_files.FullName, "missing.pdf"))));
        Assert.Empty(Of(SecurityRecord.EvidenceAttached));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NothingHappensWhileTheTrailIsOff(bool disabled)
    {
        var results = new List<bool>();
        if (disabled) Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
        // Not even a missing file matters then.
        Assert.Null(_job.Run(new Sequence { Activities = { Attached(Attach(Path.Combine(_files.FullName, "missing.pdf")), results), Sealed(Seal(), results) } }, AuditTrailSettings.Off));
        Assert.Equal([false, false], results);
        Assert.False(Directory.Exists(_job.Folder));
        Assert.Empty(_job.Store.Files);
        Assert.Equal(!disabled, _job.Messages.Any(line => line.Contains("SUPER-D058")));
        var strict = Attach(Source());
        strict.RequireRecord = true;
        Assert.IsType<InvalidOperationException>(_job.For(Guid.NewGuid()).Run(strict, AuditTrailSettings.Off));
    }

    // Never holds more than a part of the content, as a file above the memory of the machine would.
    private sealed class Endless(long length) : Stream
    {
        private long _at;
        internal int Largest { get; private set; }
        public override int Read(Span<byte> buffer)
        {
            Largest = Math.Max(Largest, buffer.Length);
            int count = (int)Math.Min(buffer.Length, length - _at);
            buffer[..count].Clear();
            _at += count;
            return count;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => new(Read(buffer.Span));
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => _at; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task ALargeFileIsReadInParts()
    {
        const long size = 48L * 1024 * 1024 + 3;
        var files = new EvidenceFiles(_job.Evidence, size, TrailJob.Limit, [_job.Store]);
        var source = new Endless(size);
        long before = GC.GetTotalAllocatedBytes(precise: true);
        var (name, content, length, sha256) = (await files.AddAsync(source, Guid.NewGuid(), default))!;
        content.Dispose();
        Assert.InRange(GC.GetTotalAllocatedBytes(precise: true) - before, 0, size / 4);
        Assert.InRange(source.Largest, 1, 1024 * 1024);
        Assert.Equal((size, size), (length, new FileInfo(Path.Combine(_job.Evidence, name)).Length));
        await using var written = File.OpenRead(Path.Combine(_job.Evidence, name));
        Assert.Equal(await SHA256.Create().ComputeHashAsync(written), sha256);
        // A source that grows beyond the limit leaves nothing.
        Assert.Null(await new EvidenceFiles(Path.Combine(_files.FullName, "small"), 1000, TrailJob.Limit, []).AddAsync(new Endless(size), Guid.NewGuid(), default));
        Assert.Empty(Directory.GetFiles(Path.Combine(_files.FullName, "small")));
    }

    [Fact]
    public async Task ACanceledCopyLeavesNothing()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var files = new EvidenceFiles(_job.Evidence, 1000, TrailJob.Limit, [_job.Store]);
        await using var source = File.OpenRead(Source());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.AddAsync(source, Guid.NewGuid(), stop.Token));
        Assert.Empty(_job.Waiting);
    }

    [Fact]
    public async Task ACanceledUploadKeepsTheRecordAndTheFile()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _job.Store.Before = async token =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        };
        AuditTrailSettings.Source = _ => _job.Settings(flush: 1);
        var done = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(TrailJob.Initialized(Attach(Source()))) { Completed = args => done.TrySetResult(args.CompletionState) };
        app.Extensions.Add(_job.Runtime);
        app.Run();
        await started.Task.WaitAsync(TimeSpan.FromMinutes(1));
        app.Cancel();
        Assert.Equal(ActivityInstanceState.Canceled, await done.Task.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Single(_job.Waiting);
        Assert.Contains(_job.Spool.SelectMany(file =>
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(stream).ReadToEnd().Split('\n');
        }), line => line.Contains(SecurityRecord.EvidenceAttached));
    }

    [Fact]
    public void ManyFilesAtOnceEachGetTheirOwnNameAndRecord()
    {
        var parallel = new System.Activities.Statements.Parallel();
        for (int i = 0; i < 12; i++) parallel.Branches.Add(Attach(Source($"{i}.txt", "content " + i)));
        Assert.Null(_job.Run(parallel));
        Assert.Equal(12, _job.Store.Files.Count);
        Assert.Empty(Findings(Download()));
    }

    [Fact]
    public async Task AFileThatEndsUpInAFolderKeepsItsNameAndIsNeverReplaced()
    {
        string sealedFolder = Path.Combine(_files.FullName, "sealed");
        var store = new FolderStore(sealedFolder, 30);
        string name = PrivateFiles.Evidence.Name(DateTime.UtcNow, Guid.NewGuid());
        await store.SaveFileAsync(new(name, new MemoryStream("first"u8.ToArray()), 5, []), default);
        await store.SaveFileAsync(new(name, new MemoryStream("other"u8.ToArray()), 5, []), default);
        Assert.Equal("first", File.ReadAllText(Path.Combine(sealedFolder, name)));
        // The retention counts from the arrival, also of a file that waited for longer than that. What a dead process left goes after a day.
        string old = PrivateFiles.Evidence.Name(DateTime.UtcNow, Guid.NewGuid()), rest = Path.Combine(sealedFolder, ".super-evidence-left");
        File.WriteAllText(Path.Combine(sealedFolder, old), "old");
        File.SetLastWriteTimeUtc(Path.Combine(sealedFolder, old), DateTime.UtcNow.AddDays(-31));
        File.WriteAllText(rest, "half");
        File.SetLastWriteTimeUtc(rest, DateTime.UtcNow.AddDays(-2));
        string next = PrivateFiles.Evidence.Name(DateTime.UtcNow.AddDays(-31), Guid.NewGuid());
        await store.SaveFileAsync(new(next, new MemoryStream(), 0, []), default);
        Assert.Equal(new[] { name, next }.Order(), Directory.GetFiles(sealedFolder).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task AFileThatAnotherProcessSendsIsLeftToIt()
    {
        var files = new EvidenceFiles(_job.Evidence, 1000, TrailJob.Limit, [_job.Store]);
        var file = await files.AddAsync(new MemoryStream(new byte[8]), Guid.NewGuid(), default);
        var recovery = files.RecoverAsync(default);
        // It only looks again, for as long as the other one can need.
        await Task.Delay(100);
        Assert.False(recovery.IsCompleted);
        Assert.True(await files.DeliverAsync(file!, default));
        file!.Content.Dispose();
        Assert.True(await recovery);
        Assert.Equal(1, _job.Store.Attempts);
        Assert.Empty(_job.Waiting);
    }

    // On Windows a virus scanner or a backup can have the file open for a moment, and nobody sends it then.
    [Fact]
    public async Task AFileThatAnotherProgramHasOpenIsSentAfterwardsOrReported()
    {
        await Add(new(_job.Evidence, 1000, TrailJob.Limit, []), new MemoryStream(new byte[8]));
        using (new FileStream(Assert.Single(_job.Waiting).FullName, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(await new EvidenceFiles(_job.Evidence, 1000, TimeSpan.Zero, [_job.Store]).RecoverAsync(default));
            Assert.Equal(0, _job.Store.Attempts);
        }
        var files = new EvidenceFiles(_job.Evidence, 1000, TrailJob.Limit, [_job.Store]);
        Task<bool> recovery;
        using (new FileStream(Assert.Single(_job.Waiting).FullName, FileMode.Open, FileAccess.Read, FileShare.None))
            recovery = files.RecoverAsync(default);
        Assert.True(await recovery);
        Assert.Single(_job.Store.Files);
        Assert.Empty(_job.Waiting);
    }

    // Keep a file as a step does that ended before its delivery.
    private static async Task Add(EvidenceFiles files, Stream source)
    {
        using var content = Assert.IsType<EvidenceFile>(await files.AddAsync(source, Guid.NewGuid(), default)).Content;
    }

    [Fact]
    public async Task ARecoveryHasMoreTimeThanAStep()
    {
        var files = new EvidenceFiles(_job.Evidence, 16 * 1024 * 1024, TimeSpan.FromMilliseconds(20), [_job.Store]);
        // Longer than a step waits, and far less than the 80 seconds for a file of this size.
        _job.Store.Before = token => Task.Delay(1000, token);
        var file = await files.AddAsync(new MemoryStream(new byte[10_000_000]), Guid.NewGuid(), default);
        Assert.False(await files.DeliverAsync(file!, default));
        file!.Content.Dispose();
        Assert.Single(_job.Waiting);
        Assert.True(await files.RecoverAsync(default));
        Assert.Equal(10_000_000, Assert.Single(_job.Store.Files).Value.Length);
        Assert.Empty(_job.Waiting);
    }

    [Fact]
    public async Task AFileIsSentEvenIfTheLimitOfTheFolderIsSmallerNow()
    {
        await Add(new(_job.Evidence, 1000, TrailJob.Limit, []), new MemoryStream(new byte[8]));
        Assert.True(await new EvidenceFiles(_job.Evidence, 1, TrailJob.Limit, [_job.Store]).RecoverAsync(default));
        Assert.Single(_job.Store.Files);
    }

    private sealed class Broken(Exception error) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw error;
    }

    // Only a problem of the trail lets the job go on.
    [Fact]
    public async Task AProblemOfTheSourceIsAnException()
    {
        var error = new IOException("The process cannot access the file because another process has locked a portion of the file.");
        var files = new EvidenceFiles(_job.Evidence, 1000, TrailJob.Limit, [_job.Store]) { Largest = 100 };
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => files.AddAsync(new Broken(error), Guid.NewGuid(), default)));
        await Assert.ThrowsAsync<ArgumentException>(() => files.AddAsync(new MemoryStream(new byte[101]), Guid.NewGuid(), default));
        await Assert.ThrowsAsync<ArgumentException>(() => files.AddAsync(new Growing(101), Guid.NewGuid(), default));
        Assert.Empty(_job.Waiting);
    }

    // The queue takes the record, but the chain has no room for it.
    [Fact]
    public void AFileWhoseRecordIsLostIsNeitherSentNorReportedAsAttached()
    {
        var attached = new List<bool>();
        Assert.Null(_job.Run(Attached(Attach(Source()), attached), _job.Settings(segments: 0)));
        Assert.Equal([false], attached);
        Assert.Empty(_job.Store.Files);
        Assert.Empty(_job.Waiting);
        Assert.Contains(_job.Messages, line => line.Contains("SUPER-D058"));
        Assert.DoesNotContain(_job.Messages, line => line.Contains("SUPER-D059"));

        var strict = Attach(Source());
        strict.RequireRecord = true;
        Assert.IsType<InvalidOperationException>(_job.For(Guid.NewGuid()).Run(strict, _job.Settings(segments: 0)));
    }

    // The queue took the record but did not say in time whether the chain has it.
    [Fact]
    public async Task AFileWhoseRecordCanStillComeStaysForALaterRun()
    {
        var files = new EvidenceFiles(_job.Evidence, 1000, TrailJob.Limit, [_job.Store]);
        var (warnings, id) = (new List<string>(), Guid.NewGuid());
        using var owner = new ExtensionDispatchTrackingParticipant(new Sequence(), false);
        var record = new SecurityRecord(ValueRedaction.FromSettings(null), null, DateTime.UtcNow, SecurityRecord.EvidenceAttached, "Reported", id);
        var evidence = new Evidence(owner, record, id, _ => false, _ => null, files, (text, _) => warnings.Add(text), (_, _) => Assert.Fail("Nothing was sent."));
        // Attached is False without a digest, and Require record fails the step.
        Assert.Null(await evidence.AttachAsync(Source(), null, default));
        Assert.Single(warnings);
        Assert.Equal(0, _job.Store.Attempts);
        Assert.Contains(id.ToString("N"), Assert.Single(_job.Waiting).Name);
        Assert.True(await files.RecoverAsync(default));
        Assert.Equal("approved"u8.ToArray(), Assert.Single(_job.Store.Files).Value);
    }

    [Fact]
    public async Task AFileThatIsAlwaysRefusedDoesNotHoldUpTheOthers()
    {
        var files = new EvidenceFiles(_job.Evidence, 1000, TrailJob.Limit, [_job.Store]);
        for (int i = 0; i < 6; i++)
            await Add(files, new MemoryStream([(byte)i]));
        int attempts = 0;
        _job.Store.RefuseFile = _ => { attempts++; return true; };
        // The whole store has a problem.
        Assert.False(await files.RecoverAsync(default));
        Assert.Equal(3, attempts);
        Assert.Equal(6, _job.Waiting.Length);
        string refused = _job.Waiting[0].Name;
        _job.Store.RefuseFile = file => file.Name == refused;
        Assert.False(await files.RecoverAsync(default));
        Assert.Equal(refused, Assert.Single(_job.Waiting).Name);
        Assert.Equal(5, _job.Store.Files.Count);
    }

    [Fact]
    public async Task TheLimitCountsEveryWaitingFile()
    {
        var files = new EvidenceFiles(_job.Evidence, 10, TrailJob.Limit, [_job.Store]);
        await Add(files, new MemoryStream(new byte[6]));
        Assert.Null(await files.AddAsync(new MemoryStream(new byte[5]), Guid.NewGuid(), default));
        // This source says that it is empty, as one that grows during the copy.
        Assert.Null(await files.AddAsync(new Growing(5), Guid.NewGuid(), default));
        Assert.Equal(6, Assert.Single(_job.Waiting).Length);
        await Add(files, new MemoryStream(new byte[4]));
        Assert.Equal(2, _job.Waiting.Length);
    }

    private sealed class Growing(int bytes) : MemoryStream(new byte[bytes])
    {
        public override long Length => 0;
    }

    [Theory]
    [InlineData(typeof(SealEvidence), typeof(SealEvidenceViewModel), "Label ControlId Inputs Outputs")]
    [InlineData(typeof(AttachEvidenceFile), typeof(AttachEvidenceFileViewModel), "FilePath Label ControlId")]
    public async Task TheDesignerShowsEveryPropertyWithItsDescription(Type type, Type view, string principal)
    {
        using var stream = type.Assembly.GetManifestResourceStream("Super.Audit.Activities.Resources.ActivitiesMetadata.json")!;
        using var metadata = JsonDocument.Parse(stream);
        var entry = Assert.Single(metadata.RootElement.GetProperty("Activities").EnumerateArray(), item => item.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal(type.GetCustomAttribute<DescriptionAttribute>()!.Description, entry.GetProperty("DescriptionKey").GetString());
        Assert.Equal(view.FullName, entry.GetProperty("ViewModelType").GetString());
        var activity = Assert.IsAssignableFrom<Activity>(Activator.CreateInstance(type));
        Assert.Equal(entry.GetProperty("DisplayNameKey").GetString(), activity.DisplayName);
        // Telemetry must not show what these steps get.
        Assert.IsAssignableFrom<ISuppressArgumentCapture>(activity);

        var declared = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        using var model = (DesignPropertiesViewModel)Activator.CreateInstance(view, new DesignServices())!;
        await model.InitializeAsync([.. declared.Select(property => new DisplayPropertyValue { Name = property.Name, Value = property.GetValue(activity), IsVisible = true })]);
        var shown = (await model.GetBrowsablePropertiesAsync()).ToDictionary(property => property.Name);
        Assert.All(declared, property => Assert.Equal(property.GetCustomAttribute<DescriptionAttribute>()!.Description, shown[property.Name].Tooltip));
        Assert.True(shown["Label"].IsRequired);
        Assert.Equal(principal, string.Join(" ", shown.Values.Where(property => property.IsPrincipal).OrderBy(property => property.OrderIndex).Select(property => property.Name)));
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
