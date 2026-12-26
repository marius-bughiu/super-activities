using System.Activities;
using System.Activities.Statements;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Diagnostics.Activities;
using Super.Extensions;
using Super.Governance.Activities;
using Super.OpenTelemetry.Activities;
using Super.Shared;
using Super.Siem.Activities;
using Super.TestFixtures;
using UiPath.Core.Activities;
using UiPath.Web.Activities.Http;
using Xunit;
using static Super.Extensions.TelemetryConventions;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Super.Audit.Activities.Tests;

#pragma warning disable SUPEREXP001 // Supply assets as a Robot host can.
public sealed class AuditTrailTests : IDisposable
{
    private const string Canary = "withheld-canary";
    private readonly TrailJob _job = new TrailJob().For(Guid.NewGuid());
    private readonly TimeSpan _retry = AuditSealer.RetryDelay;

    public void Dispose()
    {
        AuditSealer.RetryDelay = _retry;
        _job.Dispose();
    }

    private static Sequence Steps(int count, params Activity[] more)
    {
        var root = new Sequence();
        for (int i = 0; i < count; i++) root.Activities.Add(new StartProcess { DisplayName = "Step " + i, FileName = "tool" });
        foreach (var activity in more) root.Activities.Add(activity);
        return root;
    }

    [Fact]
    public void AJobLeavesOneSignedChainInOrder()
    {
        var root = new Sequence
        {
            Activities =
            {
                new GetRobotCredential { AssetName = "Portal" },
                new System.Activities.Statements.Parallel { Branches = { Steps(3), Steps(3), Steps(3) } },
                new WriteAiAuditRecord { Outcome = AiCallOutcome.Completed, Model = "demo-model" },
                new TryCatch
                {
                    Try = new StartProcess { DisplayName = "Broken", Error = new TimeoutException(Canary) },
                    Catches = { new Catch<TimeoutException>() }
                }
            }
        };
        Assert.Null(_job.Run(root));

        var records = _job.Records;
        Assert.Equal([AuditChain.Started, "run.started", "credential.read", .. Enumerable.Repeat("process.start", 9), "ai.call",
            "process.start", AuditChain.Fault, "run.completed", AuditChain.Sealed], _job.Kinds);
        // Parallel branches share the chain of their workflow.
        Assert.Single(records.Select(record => record.Text(AuditChain.Id)).Distinct());
        Assert.Equal(Enumerable.Range(0, records.Length).Select(index => index.ToString()), records.Select(record => record.Text(AuditChain.Sequence)));
        Assert.All(records, record => Assert.Equal((_job.Id.ToString(), "checkpoint-0001"), (record.Text(JobKey), record.Text(AuditChain.Checkpoint))));
        Assert.Equal(records.Length, records.Select(record => record.Text(AuditChain.RecordId)).Distinct().Count());
        Assert.Equal((false, 1), (records[0].TryGetProperty(AuditChain.Previous, out _), records[0].GetProperty(RunSegment).GetInt32()));
        var fault = records.Single(record => record.Kind() == AuditChain.Fault);
        Assert.Equal(("Broken", "System.TimeoutException", "True"), (fault.Text(ActivityDisplayName), fault.Text(ExceptionType), fault.Text(FaultHandled)));
        Assert.Equal(AuditChain.Completed, records[^1].Text(AuditChain.End));
        Assert.DoesNotContain(_job.Store.Lines, line => line.Contains(Canary));

        var verifier = _job.Verify();
        Assert.Empty(verifier.Findings);
        var chain = Assert.Single(verifier.Chains);
        Assert.Equal((_job.Id, 1L, AuditChain.Completed), (chain.Job!.Value, chain.Part, chain.End));
        verifier.Reconcile(new Dictionary<Guid, string> { [_job.Id] = "Successful" });
        Assert.Empty(verifier.Findings);
        Assert.Empty(_job.Spool);
        Assert.DoesNotContain(_job.Messages, message => message.Contains("SUPER-D029") || message.Contains("SUPER-D030"));
    }

    [Fact]
    public void AnyChangeToAnyRecordIsFoundAndNamed()
    {
        Assert.Null(_job.Run(Steps(4)));
        int count = _job.Records.Length;
        for (int record = 0; record < count; record++)
        {
            int at = record;
            void Broken(Action<List<string>> change, int sequence)
            {
                var verifier = _job.Verify(change);
                var finding = verifier.Findings[0];
                Assert.True(finding is { Note: false, File: not null }, finding.Message);
                Assert.Equal((long)sequence, finding.Sequence);
            }
            // The signature proves the next record, and that one has another digest for this record.
            Broken(lines => lines[at] = lines[at].Replace(TelemetrySchema.Version, "9.9.9"), at);
            Broken(lines => lines[at] = lines[at].Replace("{\"", "{ \""), at);
            Broken(lines => lines.Insert(at + 1, lines[at]), at);
            Broken(lines => lines.RemoveAt(at), at == count - 1 ? count - 2 : at + 1);
            if (at < count - 1) Broken(lines => (lines[at], lines[at + 1]) = (lines[at + 1], lines[at]), at + 1);
        }
        // Without its end a chain looks like one of a job that still runs.
        Assert.Equal("unsigned", _job.Verify(lines => lines.RemoveRange(3, lines.Count - 3)).Findings[0].Kind);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("spaces are not allowed", false)]
    [InlineData("AccessApproved", true)]
    public void ABusinessEventIsInTheChainWithAndWithoutTheForwarder(string? name, bool valid)
    {
        string events = Path.Combine(Path.GetDirectoryName(_job.Folder)!, "events");
        _job.ProjectSettings["Super.Siem.Properties"] = "Region";
        foreach (bool forwarder in new[] { false, true })
        {
            var accepted = new List<bool>();
            var result = new Variable<bool>();
            var send = new Sequence
            {
                Variables = { result },
                Activities =
                {
                    new StartProcess(),
                    new SendSecurityEvent
                    {
                        EventName = new InArgument<string>(_ => name), Accepted = result,
                        EventProperties = { ["Region"] = new InArgument<string>("North"), ["Customer"] = new InArgument<string>(Canary) }
                    },
                    new Assign<bool> { To = new OutArgument<bool>(result), Value = new InArgument<bool>(context => Note(accepted, result.Get(context))) }
                }
            };
            Environment.SetEnvironmentVariable("SUPER_SIEM_ENABLED", forwarder ? "true" : null);
            Environment.SetEnvironmentVariable("SUPER_SIEM_FILE_DIRECTORY", forwarder ? events : null);
            try { Assert.Null(_job.For(Guid.NewGuid()).Run(send)); }
            finally
            {
                Environment.SetEnvironmentVariable("SUPER_SIEM_ENABLED", null);
                Environment.SetEnvironmentVariable("SUPER_SIEM_FILE_DIRECTORY", null);
            }
            Assert.Equal([valid], accepted);
            Assert.Equal(valid ? 0 : 1, _job.Messages.Count(message => message.Contains("SUPER-D014")));
            var records = _job.Records.Where(record => record.Text(JobKey) == _job.Id.ToString()).ToArray();
            var business = records.Where(record => record.Kind() == "business").ToArray();
            Assert.Equal(valid ? 1 : 0, business.Length);
            string written = Directory.Exists(events) ? string.Concat(Directory.GetFiles(events, "*.jsonl").Select(File.ReadAllText)) : "";
            Assert.Equal(forwarder && valid, written.Contains("\"business\""));
            if (valid)
            {
                // Both destinations hold the same record.
                Assert.Equal(forwarder, written.Contains(business[0].Text(AuditChain.RecordId)!));
                Assert.Equal((name, "North"), (business[0].Text(TelemetrySchema.Prefix + "security.label"), business[0].Text(TelemetrySchema.Prefix + "property.Region")));
                Assert.Equal(["process.start", "business"], records.Select(record => record.Kind()).Where(kind => kind is "process.start" or "business"));
            }
            Assert.DoesNotContain(_job.Store.Lines, line => line.Contains(Canary));
        }
        Assert.Empty(_job.Verify().Findings);
    }

    private static bool Note(List<bool> values, bool value)
    {
        values.Add(value);
        return value;
    }

    [Fact]
    public void ABusinessEventNeedsAnEnabledDestination()
    {
        var root = new SendSecurityEvent { EventName = "not valid" };
        Assert.Null(_job.Run(root, AuditTrailSettings.Off));
        Assert.DoesNotContain(_job.Messages, message => message.Contains("SUPER-D014"));
        Assert.Empty(_job.Store.Segments);
    }

    private static Sequence Inputs() => new()
    {
        Activities =
        {
            new StartProcess { FileName = "tool", Arguments = Canary },
            new NetHttpRequest { DisplayName = "Call", RequestUrl = "https://example.invalid/" + Canary },
            new NetHttpRequest { DisplayName = "Again", RequestUrl = "https://example.invalid/" + Canary },
            new GetRobotCredential { AssetName = "Portal", Secret = Canary, User = Canary }
        }
    };

    private JsonElement[] Actions() => [.. _job.Records.Where(record => record.Text(ActivityDisplayName) != null)];

    private static string[] Names(JsonElement record) =>
        [.. record.EnumerateObject().Where(item => item.Name.StartsWith(ArgumentPrefix)).Select(item => item.Name[ArgumentPrefix.Length..])];

    [Fact]
    public void InputsBecomeKeyedFingerprints()
    {
        UseHmac();
        Assert.Null(_job.Run(Inputs(), _job.Settings(inputs: true)));
        var actions = Actions();
        Assert.Equal([["Arguments", "FileName"], ["RequestUrl"], ["RequestUrl"], ["AssetName"]], actions.Select(Names));
        Assert.All(actions[..3], action => Assert.All(Names(action), name => Assert.Matches(@"\A\[hmac:[0-9a-f]{64}\]\z", action.Text(ArgumentPrefix + name))));
        // Equal values have equal fingerprints, so an auditor can compare them.
        Assert.Equal(actions[1].Text(ArgumentPrefix + "RequestUrl"), actions[2].Text(ArgumentPrefix + "RequestUrl"));
        // The name of an asset identifies a credential read. Nothing else about it is kept, not even a fingerprint.
        Assert.Equal("Portal", actions[3].Text(ArgumentPrefix + "AssetName"));
        Assert.DoesNotContain(_job.Store.Lines, line => line.Contains(Canary));
        Assert.Empty(_job.Verify().Findings);
    }

    // A keyed hash of a password would let somebody with the key check a guess.
    [Fact]
    public void AnInputThatRepeatsASecretOfTheWorkflowHasNoFingerprint()
    {
        UseHmac();
        const string secret = "vault-canary-value";
        Assert.Null(_job.Run(new Sequence
        {
            Activities =
            {
                new GetRobotCredential { AssetName = "Portal", Secret = secret },
                new StartProcess { FileName = "tool", Arguments = "--key " + secret }
            }
        }, _job.Settings(inputs: true)));
        Assert.Equal([["AssetName"], ["FileName"]], Actions().Select(Names));
        Assert.DoesNotContain(_job.Store.Lines, line => line.Contains(secret) || line.Contains(Plain("--key " + secret)));
    }

    private void UseHmac()
    {
        _job.ProjectSettings[SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"audit-v1","mode":"hmac"}""";
        _job.ProjectSettings[SuperExtensionsSettingKeys.RedactionHmacKey] = "asset:Key";
        _job.ProjectSettings["asset:Key"] = Convert.ToBase64String(new byte[32]);
    }

    private static string Plain(string text) => $"[hmac:{Convert.ToHexString(HMACSHA256.HashData(new byte[32], Encoding.UTF8.GetBytes(text))).ToLowerInvariant()}]";

    // A captured value is cut at its limit, and detected parts are replaced. A fingerprint of that text would be
    // the same for different inputs, and nobody could compare it with a known value.
    [Fact]
    public void AFingerprintCoversTheOriginalInput()
    {
        UseHmac();
        string common = new('x', 5000);
        string[] values = [common + "1", common + "2", "4111111111111111", "transfer to jane@example.com", "customer-4711", "  Gr\u00fc\u00dfe\n"];
        var root = new Sequence();
        foreach (string value in values) root.Activities.Add(new StartProcess { FileName = new InArgument<string>(_ => value) });
        Assert.Null(_job.Run(root, _job.Settings(inputs: true)));
        Assert.Equal(values.Select(Plain), Actions().Select(action => action.Text(ArgumentPrefix + "FileName")));
        // Look for whole values. A random ID or digest can contain four digits by chance.
        Assert.DoesNotContain(_job.Store.Lines, line => line.Contains("customer-") || line.Contains(values[2]) || line.Contains("jane") || line.Contains("xxx"));
    }

    [Fact]
    public void OnlyAPlainValueHasAFingerprint()
    {
        UseHmac();
        var policy = ValueRedaction.Create(new RunConfiguration(_job.Runtime.Settings, provider: (IConfigurationAssetProvider)_job.Runtime.Settings), [], [], 1024);
        Assert.Equal(Plain("4711"), policy.FingerprintValue(4711));
        Assert.Equal(Plain("1.5"), policy.FingerprintValue(1.5m));
        Assert.Equal(Plain("Monday"), policy.FingerprintValue(DayOfWeek.Monday));
        Assert.All(new object?[] { null, "", new SecureString(), new[] { "4711" }, new List<int> { 1 }, new Dictionary<string, string> { ["Id"] = "4711" }, new object() },
            value => Assert.Null(policy.FingerprintValue(value)));
        Assert.Null(new ValueRedaction().FingerprintValue("4711"));
    }

    [Fact]
    public void AnInputWithACredentialOfTheRunHasNoFingerprint()
    {
        UseHmac();
        string key = _job.ProjectSettings["asset:Key"];
        Assert.Null(_job.Run(new StartProcess { FileName = "tool", Arguments = "--key " + key }, _job.Settings(inputs: true)));
        Assert.Equal(["FileName"], Names(Assert.Single(Actions())));
        Assert.DoesNotContain(_job.Store.Lines, line => line.Contains(key) || line.Contains(Plain("--key " + key)));
    }

    [Fact]
    public void OnlyAnInputThatARuleListsIsReadable()
    {
        _job.ProjectSettings[SuperExtensionsSettingKeys.ActivityRules] =
            """[{"displayName":"StartProcess","arguments":["FileName"]},{"displayName":"*","arguments":["AssetName"]}]""";
        Assert.Null(_job.Run(Inputs(), _job.Settings(inputs: true)));
        var actions = Actions();
        Assert.Equal([["FileName"], [], [], ["AssetName"]], actions.Select(Names));
        Assert.Equal("tool", actions[0].Text(ArgumentPrefix + "FileName"));
        Assert.DoesNotContain(_job.Store.Lines, line => line.Contains(Canary));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutAKeyOrTheSettingNoInputIsRecorded(bool capture)
    {
        Assert.Null(_job.Run(new StartProcess { FileName = Canary }, _job.Settings(inputs: capture)));
        Assert.DoesNotContain(_job.Store.Lines, line => line.Contains("activity.argument") || line.Contains(Canary));
    }

    [Fact]
    public void AFaultedJobEndsItsChain()
    {
        Assert.IsType<TimeoutException>(_job.Run(new StartProcess { Error = new TimeoutException() }));
        Assert.Equal([AuditChain.Started, "run.started", "process.start", AuditChain.Fault, "run.faulted", AuditChain.Sealed], _job.Kinds);
        Assert.Empty(_job.Verify().Findings);
    }

    [Fact]
    public void ProvenanceIsPartOfTheChain()
    {
        Assert.Null(_job.Run(new StartProcess()));
        var described = _job.Records.Where(record => record.Kind() == AuditChain.Package).ToArray();
        Assert.Equal("package", described[0].Text(AuditChain.ProvenanceKind));
        Assert.Contains("\"signature\":", described[0].Text(AuditChain.Provenance));
        var names = described.Where(record => record.Text(AuditChain.ProvenanceKind) == "assemblies")
            .SelectMany(record => JsonDocument.Parse(record.Text(AuditChain.Provenance)!).RootElement.GetProperty("assemblies").EnumerateArray())
            .Select(assembly => assembly.GetProperty("name").GetString()).ToArray();
        Assert.Contains("Super.Audit.Activities", names);
        Assert.Empty(_job.Verify().Findings);
    }

    [Fact]
    public void EveryFewRecordsACheckpointClosesASegment()
    {
        Assert.Null(_job.Run(Steps(300), _job.Settings(records: 50)));
        var records = _job.Records;
        Assert.True(_job.Store.Segments.Length > 3);
        Assert.Equal(Enumerable.Range(1, _job.Store.Segments.Length), _job.Store.Segments.Select(segment => segment.Checkpoint));
        Assert.Equal([.. Enumerable.Repeat(AuditChain.Continued, _job.Store.Segments.Length - 1), AuditChain.Completed],
            records.Where(record => record.Kind() == AuditChain.Sealed).Select(record => record.Text(AuditChain.End)));
        Assert.Empty(_job.Verify().Findings);
        Assert.Equal(300, records.Count(record => record.Kind() == "process.start"));

        // One whole segment is gone.
        int first = _job.Store.Lines.ToList().FindIndex(line => line.Contains("audit.signature.")) + 1;
        int second = _job.Store.Lines.ToList().FindIndex(first, line => line.Contains("audit.signature.")) + 1;
        Assert.Equal("missing", _job.Verify(lines => lines.RemoveRange(first, second - first)).Findings[0].Kind);
        // The end is gone.
        Assert.Equal("open", Assert.Single(_job.Verify(lines => lines.RemoveRange(first, lines.Count - first)).Findings).Kind);
    }

    private (WorkflowApplication App, Task Idle, Task Done) Host(Activity root, MemoryInstanceStore store, AuditTrailSettings settings)
    {
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AuditTrailSettings.Source = _ => settings;
        var app = new WorkflowApplication(root)
        {
            InstanceStore = store, Idle = _ => idle.TrySetResult(), Unloaded = _ => done.TrySetResult(), Aborted = _ => done.TrySetResult()
        };
        app.Extensions.Add(_job.Runtime);
        return (app, idle.Task, done.Task);
    }

    [Fact]
    public async Task ASuspendedJobHasAChainForEachPart()
    {
        var root = TrailJob.Initialized(new Sequence { Activities = { new StartProcess(), new WaitForSignal(), new StartProcess() } });
        var store = new MemoryInstanceStore();
        var (app, idle, done) = Host(root, store, _job.Settings());
        app.Run(TrailJob.Limit);
        await idle.WaitAsync(TrailJob.Limit);
        app.Unload(TrailJob.Limit);
        await done.WaitAsync(TrailJob.Limit);
        // Nobody can tell yet whether the rest is missing or has not happened.
        var first = _job.Verify();
        Assert.Equal("open", Assert.Single(first.Findings).Kind);
        first.Reconcile(new Dictionary<Guid, string> { [_job.Id] = "Suspended" });
        Assert.True(Assert.Single(first.Findings).Note);

        var (next, _, finished) = Host(root, store, _job.Settings());
        next.Load(app.Id, TrailJob.Limit);
        next.ResumeBookmark(WaitForSignal.BookmarkName, "go", TrailJob.Limit);
        await finished.WaitAsync(TrailJob.Limit);
        var verifier = _job.Verify();
        Assert.Empty(verifier.Findings);
        Assert.Equal([(1L, AuditChain.Suspended), (2L, AuditChain.Completed)], verifier.Chains.OrderBy(chain => chain.Part).Select(chain => (chain.Part, chain.End!)));

        // The first part is gone.
        var second = verifier.Chains.Single(chain => chain.Part == 2).Id.ToString();
        Assert.Equal("missing", Assert.Single(_job.Verify(lines =>
        {
            int start = lines.FindIndex(line => line.Contains(second));
            var kept = lines.GetRange(start, 1 + lines.FindIndex(start, line => line.Contains("audit.signature.")) - start);
            lines.Clear();
            lines.AddRange(kept);
        }).Findings).Kind);
    }

    [Fact]
    public async Task ALongWaitDoesNotLeaveRecordsWithoutASignature()
    {
        var (app, idle, done) = Host(TrailJob.Initialized(new Sequence { Activities = { new StartProcess(), new WaitForSignal() } }), new MemoryInstanceStore(), _job.Settings(seconds: 0.2));
        app.Run(TrailJob.Limit);
        await idle.WaitAsync(TrailJob.Limit);
        await Until(() => _job.Kinds.Contains("process.start"));
        app.Abort();
        await done.WaitAsync(TrailJob.Limit);
        await Until(() => _job.Spool.Length == 0 && _job.Kinds.Contains("run.completed"));
        Assert.Empty(_job.Verify().Findings);
    }

    private static async Task Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TrailJob.Limit, "The condition did not become true.");
            await Task.Delay(20);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task AServiceThatDoesNotAnswerDelaysTheJobOnlyToItsLimitAndALaterRunFinishesTheTrail(bool stuck, bool store)
    {
        Func<CancellationToken, Task> broken = stuck ? token => Task.Delay(Timeout.InfiniteTimeSpan, token) : _ => throw new HttpRequestException(Canary);
        if (store) _job.Store.Before = broken;
        else _job.Signer.Before = broken;
        var clock = Stopwatch.StartNew();
        Assert.Null(_job.Run(Steps(3), _job.Settings(flush: 1)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), clock.Elapsed.ToString());
        Assert.Empty(_job.Store.Segments);
        string left = Assert.Single(_job.Spool).FullName;
        await Until(() => _job.Messages.Any(message => message.Contains("SUPER-D030")));
        Assert.DoesNotContain(_job.Messages, message => message.Contains(Canary));
        // The job ran, and until its trail arrives the reconciliation says so.
        var verifier = _job.Verify();
        verifier.Reconcile(new Dictionary<Guid, string> { [_job.Id] = "Successful" });
        Assert.Equal("no_chain", Assert.Single(verifier.Findings).Kind);

        (_job.Signer.Before, _job.Store.Before) = (null, null);
        var earlier = _job.Id;
        // The second run waits until the recovery is done. A real one leaves the rest to the next run.
        var root = Steps(1, new While(_ => File.Exists(left)) { Body = new Delay { Duration = new InArgument<TimeSpan>(_ => TimeSpan.FromMilliseconds(20)) } });
        Assert.Null(_job.For(Guid.NewGuid()).Run(root));
        verifier = _job.Verify();
        Assert.Empty(verifier.Findings);
        Assert.Equal(new[] { earlier, _job.Id }.Order(), verifier.Chains.Select(chain => chain.Job!.Value).Order());
        Assert.Empty(_job.Spool);
    }

    [Fact]
    public void APauseOfTheServiceDuringTheJobIsHiddenByAnotherAttempt()
    {
        AuditSealer.RetryDelay = TimeSpan.FromMilliseconds(50);
        int attempts = 0;
        _job.Signer.Before = _ => Interlocked.Increment(ref attempts) < 4 ? throw new HttpRequestException() : Task.CompletedTask;
        Assert.Null(_job.Run(Steps(20, new Delay { Duration = new InArgument<TimeSpan>(_ => TimeSpan.FromSeconds(1)) }, new StartProcess()), _job.Settings(records: 10)));
        Assert.Empty(_job.Verify().Findings);
        Assert.Empty(_job.Spool);
    }

    [Fact]
    public async Task OnlyTheStoreThatFailedGetsASegmentAgain()
    {
        AuditSealer.RetryDelay = TimeSpan.FromMilliseconds(50);
        var second = new TestStore();
        int attempts = 0;
        second.Before = _ => Interlocked.Increment(ref attempts) < 3 ? throw new HttpRequestException() : Task.CompletedTask;
        string opening = Opening();
        using (var sink = new AuditTrailSink(_job.Settings(records: 1, stores: [_job.Store, second]), opening, null) { End = AuditChain.Completed })
        {
            for (int i = 0; i < 3; i++) await sink.ExportAsync([Business(opening)], default);
            await Until(() => second.Segments.Length >= 3);
            await sink.ExportAsync([Business(opening)], default);
        }
        Assert.Equal(_job.Store.Lines, second.Lines);
        Assert.Equal(_job.Store.Segments.Length, _job.Store.Segments.DistinctBy(segment => (segment.Chain, segment.Checkpoint)).Count());
        Assert.Empty(_job.Verify().Findings);
    }

    [Fact]
    public async Task LaterRunsSendASegmentOnlyToTheStoreThatDoesNotHaveIt()
    {
        var second = new TestStore();
        second.Before = _ => throw new HttpRequestException();
        string opening = Opening();
        for (int run = 0; run < 3; run++)
            using (var sink = new AuditTrailSink(_job.Settings(flush: 1, stores: [_job.Store, second]), opening, null) { End = AuditChain.Completed })
                await sink.ExportAsync([Business(opening)], default);
        Assert.Equal(3, _job.Spool.Length);
        Assert.Equal(3, _job.Store.Segments.Length);
        Assert.Equal(3, _job.Store.Segments.DistinctBy(segment => segment.Chain).Count());
        // Someone looks at the local files in the meantime.
        Assert.Empty(_job.VerifyFolder(_job.Folder).Findings);

        second.Before = null;
        using (var sink = new AuditTrailSink(_job.Settings(stores: [_job.Store, second]), opening, null) { End = AuditChain.Completed })
            await Until(() => _job.Spool.Length <= 1 && second.Segments.Length >= 3);
        Assert.Empty(_job.Spool);
        Assert.Equal(_job.Store.Lines, second.Lines);
        Assert.Empty(_job.Verify().Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStoreThatFailsDoesNotHoldUpTheOther(bool answers)
    {
        var first = new TestStore { Before = stop => answers ? throw new HttpRequestException() : Task.Delay(Timeout.InfiniteTimeSpan, stop) };
        string opening = Opening();
        // If the first store never answers, the other one has half of this time for all segments. Slow machines need two seconds for 15.
        using (var sink = new AuditTrailSink(_job.Settings(records: 1, flush: 8, stores: [first, _job.Store]), opening, null) { End = AuditChain.Completed })
            for (int i = 0; i < 10; i++) await sink.ExportAsync([Business(opening)], default);
        Assert.Empty(first.Segments);
        Assert.InRange(_job.Store.Segments.Length, 11, 64);
        // In order, and each only once.
        Assert.Equal(Enumerable.Range(1, _job.Store.Segments.Length), _job.Store.Segments.Select(segment => segment.Checkpoint));
        Assert.Empty(_job.Verify().Findings);
        Assert.Equal(_job.Store.Segments.Length, _job.Spool.Length);
    }

    [Fact]
    public async Task EarlierSegmentsReachTheStoreThatWorks()
    {
        var first = new TestStore { Before = _ => throw new HttpRequestException() };
        _job.Store.Before = first.Before;
        string opening = Opening();
        for (int run = 0; run < 3; run++)
            using (var sink = new AuditTrailSink(_job.Settings(flush: 1, stores: [first, _job.Store]), opening, null) { End = AuditChain.Completed })
                await sink.ExportAsync([Business(opening)], default);
        Assert.Empty(_job.Store.Segments);
        _job.Store.Before = null;
        using (new AuditTrailSink(_job.Settings(flush: 1, stores: [first, _job.Store]), opening, null) { End = AuditChain.Completed })
            await Until(() => _job.Store.Segments.Length >= 3);
        Assert.Equal(4, _job.Store.Segments.DistinctBy(segment => segment.Chain).Count());
        Assert.Equal(4, _job.Spool.Length);
        Assert.Empty(_job.Verify().Findings);
    }

    [Fact]
    public async Task ManyCheckpointsDoNotRepeatAnAttemptThatHasJustFailed()
    {
        AuditSealer.RetryDelay = TimeSpan.FromHours(1);
        int attempts = 0;
        _job.Signer.Before = _ => Interlocked.Increment(ref attempts) == 1 ? throw new HttpRequestException() : Task.CompletedTask;
        string opening = Opening();
        using (var sink = new AuditTrailSink(_job.Settings(records: 1), opening, null) { End = AuditChain.Completed })
        {
            for (int i = 0; i < 20; i++) await sink.ExportAsync([Business(opening)], default);
            await Until(() => Volatile.Read(ref attempts) > 0);
            await sink.ExportAsync([Business(opening)], default);
            await Task.Delay(300);
            Assert.Equal(1, Volatile.Read(ref attempts));
        }
        // The end of the run does not wait for the hour.
        Assert.Empty(_job.Spool);
        Assert.Equal(22, _job.Store.Segments.Length);
        Assert.Empty(_job.Verify().Findings);
    }

    [Theory]
    [InlineData("Suspended", true)]
    [InlineData("Terminating", true)]
    [InlineData("Faulted", false)]
    public void AJobThatIsStillActiveCanHaveNoChainYet(string state, bool note)
    {
        var verifier = _job.Verify();
        verifier.Reconcile(new Dictionary<Guid, string> { [_job.Id] = state });
        Assert.Contains(verifier.Findings, finding => finding.Kind == "no_chain" && finding.Note == note);
    }

    // The process died before it could write a checkpoint.
    [Fact]
    public void ASegmentWithoutACheckpointIsSignedLaterAndSaysSo()
    {
        Assert.Null(_job.Run(Steps(2)));
        var lines = _job.Store.Lines;
        Directory.CreateDirectory(_job.Folder);
        File.WriteAllText(Path.Combine(_job.Folder, "super-audit-20260319T1015300000000Z-0123456789abcdef0123456789abcdef.jsonl"),
            string.Concat(lines[..4].Select(line => line + "\n")) + lines[4][..50]);
        File.WriteAllText(Path.Combine(_job.Folder, "super-audit-20260319T1015290000000Z-0123456789abcdef0123456789abcdef.jsonl"), "{\"note\":1}\n");
        var other = new TestStore();
        Assert.Null(_job.For(Guid.NewGuid()).Run(new Delay { Duration = new InArgument<TimeSpan>(_ => TimeSpan.FromSeconds(1)) }, _job.Settings(stores: [other])));
        // The file that is not a segment stays for a person to look at.
        Assert.Equal("{\"note\":1}\n", File.ReadAllText(Assert.Single(_job.Spool).FullName));
        Assert.Contains(_job.Messages, message => message.Contains("SUPER-D030"));

        var recovered = other.Segments[0];
        string[] text = System.Text.Encoding.UTF8.GetString(recovered.Content).Split('\n');
        Assert.Equal(lines[..4], text[..4]);
        Assert.Equal((AuditChain.Abandoned, "4"), (JsonNode.Parse(text[4])![AuditChain.End]!.GetValue<string>(), JsonNode.Parse(text[4])![AuditChain.Sequence]!.ToString()));
        Assert.Equal("abandoned", Assert.Single(_job.Verify(all =>
        {
            all.Clear();
            all.AddRange(text[..^1]);
        }).Findings).Kind);
    }

    [Fact]
    public void ADiskWithoutSpaceNeverStopsTheJobAndLeavesNoChain()
    {
        Assert.Null(_job.Run(Steps(3), _job.Settings(megabytes: 0)));
        Assert.Empty(_job.Store.Segments);
        Assert.Contains(_job.Messages, message => message.Contains("SUPER-D030"));
        var verifier = _job.Verify();
        verifier.Reconcile(new Dictionary<Guid, string> { [_job.Id] = "Successful" });
        Assert.Contains(verifier.Findings, finding => finding is { Kind: "no_chain", Note: false });
    }

    private string Opening() => AuditChain.Event(new JsonObject
    {
        [TelemetrySchema.Prefix + "security.version"] = "1.2.0", [SchemaVersion] = "1.2.0", [JobKey] = _job.Id.ToString()
    }, AuditChain.Started, "Started", DateTime.UtcNow).ToJsonString();

    private static SinkEvent Business(string opening, int length = 0)
    {
        var record = AuditChain.Event(JsonNode.Parse(opening)!.AsObject(), "business", "Reported", DateTime.UtcNow);
        if (length > 0) record[TelemetrySchema.Prefix + "security.label"] = new string('x', length - record.ToJsonString().Length);
        return new("x", new Dictionary<string, string> { ["Record"] = record.ToJsonString() });
    }

    // The stores and super audit verify rely on this limit.
    [Fact]
    public async Task TheLargestSegmentStaysBelowFourMebibytes()
    {
        string opening = Opening();
        using (var sink = new AuditTrailSink(_job.Settings(records: 10000), opening, null) { End = AuditChain.Completed })
        {
            // Almost enough for a checkpoint, and then a whole batch of the largest records.
            await sink.ExportAsync([.. Enumerable.Range(0, 15).Select(_ => Business(opening, 65000))], default);
            await sink.ExportAsync([.. Enumerable.Range(0, AuditTrailSink.BatchSize).Select(_ => Business(opening, 64 * 1024))], default);
        }
        Assert.InRange(_job.Store.Segments[0].Content.Length, 2 * AuditTrailSink.SegmentBytes, 4 * 1024 * 1024 - 256 * 1024);
        Assert.Empty(_job.Verify().Findings);
    }

    // The key is slow at first and then fast enough for everything that is in the queue.
    [Theory]
    [InlineData(70, true)]
    [InlineData(20, false)]
    public async Task CheckpointsBeyondTheQueueAreReportedAlsoWhenTheQueueEmptiesItself(int checkpoints, bool full)
    {
        // This run makes no other attempt.
        AuditSealer.RetryDelay = TimeSpan.FromHours(1);
        var (busy, ready) = (new TaskCompletionSource(), new TaskCompletionSource());
        _job.Signer.Before = _ =>
        {
            busy.TrySetResult();
            return ready.Task;
        };
        // An authority that does not answer is another problem and must not hide this one.
        using var client = new HttpClient(new Unreachable());
        var messages = new System.Collections.Concurrent.ConcurrentQueue<string>();
        string opening = Opening();
        using (var sink = new AuditTrailSink(_job.Settings(records: 1, flush: 30, timestamps: new(client, "https://time.example.com")), opening, (message, _) => messages.Enqueue(message)) { End = AuditChain.Completed })
        {
            await sink.ExportAsync([Business(opening)], default);
            await busy.Task.WaitAsync(TrailJob.Limit);
            for (int i = 1; i < checkpoints; i++) await sink.ExportAsync([Business(opening)], default);
            ready.SetResult();
            await Until(() => _job.Store.Segments.Length == Math.Min(checkpoints, 64));
        }
        Assert.Contains(messages, message => message.Contains("no timestamp"));
        // The last checkpoint of the run comes on top.
        Assert.Equal(full ? checkpoints - 64 : 0, _job.Spool.Length);
        Assert.Equal(full ? 1 : 0, messages.Count(message => message.Contains("stay in the local folder for another attempt")));
        Assert.Equal(checkpoints + 1, _job.Store.Segments.Length + _job.Spool.Length);

        _job.Signer.Before = null;
        // Later runs bring the rest, and nothing is missing.
        using (var later = new AuditTrailSink(_job.Settings(), opening, null) { End = AuditChain.Completed })
        {
            await later.ExportAsync([Business(opening)], default);
            await Until(() => _job.Store.Segments.Length == checkpoints + 1);
        }
        Assert.Empty(_job.Verify().Findings);
    }

    // The checkpoints of the current run always arrive. They must not hide that an earlier one still waits.
    [Fact]
    public async Task AnEarlierSegmentIsTriedAgainWhileTheRunIsHealthy()
    {
        AuditSealer.RetryDelay = TimeSpan.FromMilliseconds(50);
        var second = new TestStore();
        var settings = _job.Settings(records: 1, flush: 1, stores: [_job.Store, second]);
        string opening = Opening();
        Guid earlier = default;
        _job.Store.Refuse = second.Refuse = segment =>
        {
            earlier = segment.Chain;
            return true;
        };
        using (var sink = new AuditTrailSink(settings, opening, null) { End = AuditChain.Completed }) { }
        Assert.Single(_job.Spool);

        int attempts = 0;
        bool closed = true;
        _job.Store.Refuse = null;
        second.Refuse = segment => segment.Chain == earlier && (++attempts > 0 & Volatile.Read(ref closed));
        var messages = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using (var sink = new AuditTrailSink(_job.Settings(records: 1, stores: [_job.Store, second]), opening, (message, _) => messages.Enqueue(message)) { End = AuditChain.Completed })
        {
            await Until(() => Volatile.Read(ref attempts) > 0);
            await sink.ExportAsync([Business(opening)], default);
            await Until(() => second.Segments.Length == 1 && Volatile.Read(ref attempts) > 3);
            // Nothing else happens in this run. Only the time brings the next attempt.
            Volatile.Write(ref closed, false);
            await Until(() => second.Segments.Length == 2 && _job.Spool.Length == 0);
        }
        Assert.Contains("stay in the local folder", Assert.Single(messages));
        // The store that already had it did not get it with every attempt.
        Assert.Single(_job.Store.Segments, segment => segment.Chain == earlier);
        Assert.Equal(_job.Store.Lines, second.Lines);
        Assert.Empty(_job.Verify().Findings);
    }

    // An earlier run left more than one attempt takes, or this run closed more than its queue holds.
    [Theory]
    [InlineData(25, false)]
    [InlineData(70, true)]
    public async Task AHealthyRunEmptiesTheFolder(int checkpoints, bool same)
    {
        AuditSealer.RetryDelay = TimeSpan.FromMilliseconds(50);
        string opening = Opening();
        var (busy, ready) = (new TaskCompletionSource(), new TaskCompletionSource());
        _job.Signer.Before = same ? _ =>
        {
            busy.TrySetResult();
            return ready.Task;
        } : _ => throw new HttpRequestException();
        async Task Fill(AuditTrailSink sink)
        {
            await sink.ExportAsync([Business(opening)], default);
            // The first one is no longer in the queue of the worker when the others follow.
            if (same) await busy.Task.WaitAsync(TrailJob.Limit);
            for (int i = 1; i < checkpoints; i++) await sink.ExportAsync([Business(opening)], default);
        }
        if (!same)
        {
            using (var sink = new AuditTrailSink(_job.Settings(records: 1, flush: 1), opening, null) { End = AuditChain.Completed }) await Fill(sink);
            Assert.Equal(checkpoints + 1, _job.Spool.Length);
            _job.Signer.Before = null;
        }
        using (var sink = new AuditTrailSink(_job.Settings(records: 1, flush: 30), opening, null) { End = AuditChain.Completed })
        {
            if (same) await Fill(sink);
            ready.SetResult();
            await Until(() => _job.Spool.Length == 0);
        }
        Assert.Equal(checkpoints + (same ? 1 : 2), _job.Store.Segments.Length);
        Assert.Empty(_job.Verify().Findings);
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new HttpRequestException(Canary);
    }

    [Fact]
    public async Task EachKindOfWriteProblemIsReportedOnce()
    {
        var messages = new List<string>();
        string opening = Opening();
        bool broken = false;
        using (var sink = new AuditTrailSink(_job.Settings(records: 3), opening, (message, _) => messages.Add(message)) { End = AuditChain.Completed })
        {
            // The checkpoint fails first and later records do.
            int calls = 0;
            sink.Lost = () => broken || ++calls == 2 ? throw new IOException(Canary) : 0;
            await sink.ExportAsync([Business(opening), Business(opening)], default);
            Assert.Equal("The audit trail could not write a checkpoint.", Assert.Single(messages));
            broken = true;
            for (int i = 0; i < 2; i++) await Assert.ThrowsAsync<IOException>(async () => await sink.ExportAsync([Business(opening)], default));
            broken = false;
        }
        Assert.Equal(2, messages.Count);
        Assert.StartsWith("The audit trail lost records", messages[1]);
        Assert.Empty(_job.Verify().Findings);
    }

    [Fact]
    public async Task LostRecordsLeaveAGapThatVerifyReports()
    {
        long lost = 0;
        var opening = Opening();
        var messages = new List<string>();
        using (var sink = new AuditTrailSink(_job.Settings(), opening, (message, _) => messages.Add(message)) { Lost = () => lost, End = AuditChain.Completed })
        {
            SinkEvent Record() => Business(opening);
            await sink.ExportAsync([Record()], default);
            Assert.Empty(messages);
            lost = 5;
            await sink.ExportAsync([Record()], default);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await sink.ExportAsync([Record()], new CancellationToken(true)));
            // The last ones are lost while the queue closes.
            lost = 7;
        }
        Assert.Equal([AuditChain.Started, "business", AuditChain.Gap, "business", AuditChain.Gap, AuditChain.Sealed], _job.Kinds);
        // Everything else arrived, so this is the only sign of the loss outside the chain.
        Assert.StartsWith("The audit trail lost records because its queue was full", Assert.Single(messages));
        var gaps = _job.Verify().Findings;
        Assert.Equal([("gap", 2L), ("gap", 4L)], gaps.Select(finding => (finding.Kind, finding.Sequence!.Value)));
        Assert.Contains("lost 5 records", gaps[0].Message);
    }

    [Fact]
    public async Task AWriteErrorIsNotReportedAgainWithItsGap()
    {
        long lost = 0;
        string opening = Opening();
        var messages = new List<string>();
        using (var sink = new AuditTrailSink(_job.Settings(), opening, (message, _) => messages.Add(message)) { End = AuditChain.Completed })
        {
            sink.Lost = () => throw new IOException(Canary);
            await Assert.ThrowsAsync<IOException>(async () => await sink.ExportAsync([Business(opening)], default));
            sink.Lost = () => lost;
            lost = 1;
            await sink.ExportAsync([Business(opening)], default);
        }
        Assert.Contains(AuditChain.Gap, _job.Kinds);
        Assert.Contains("could not write to its local folder", Assert.Single(messages));
    }

    [Theory]
    [InlineData(70_000, 1)]
    [InlineData(100, 0)]
    public async Task ARecordThatIsTooLargeIsReportedInTheLog(int length, int warnings)
    {
        Assert.Null(_job.Run(new Describe { Length = length }));
        if (warnings > 0) await Until(() => _job.Messages.Any(message => message.Contains("SUPER-D030")));
        Assert.Equal(warnings, _job.Kinds.Count(kind => kind == AuditChain.Gap));
        Assert.Equal(warnings, _job.Messages.Count(message => message.Contains("SUPER-D030") && message.Contains("too large")));
        Assert.Equal(warnings, _job.Verify().Findings.Count);
        Assert.Empty(_job.Spool);
    }

    /// <summary>Reports provenance of a chosen size.</summary>
    private sealed class Describe : CodeActivity
    {
        public int Length { get; init; }

        protected override void Execute(CodeActivityContext context)
        {
            var owner = SuperExtensions.TryDispatcherFor(context)!;
            AuditTrailExtension.In(owner)!.Describe(owner, SuperExtensions.ContextForRun(context)!, "package", $"\"{new string('x', Length)}\"", DateTime.UtcNow);
        }
    }

    [Fact]
    public void TwoWorkflowsOfOneJobHaveAChainEach()
    {
        Assert.Null(_job.Run(Steps(1)));
        Assert.Null(_job.Run(Steps(1)));
        var verifier = _job.Verify();
        Assert.Equal(2, verifier.Chains.Count);
        verifier.Reconcile(new Dictionary<Guid, string> { [_job.Id] = "Successful" });
        Assert.Empty(verifier.Findings);

        // The job still has a chain without the first one. Only the link in the second one shows the loss.
        string[] order = [.. _job.Store.Segments.Select(segment => segment.Chain.ToString())];
        void Without(int chain, string? kind)
        {
            string id = order[chain];
            verifier = _job.Verify(lines =>
            {
                int start = lines.FindIndex(line => line.Contains($"chain.id\":\"{id}"));
                lines.RemoveRange(start, 1 + lines.FindIndex(start, line => line.Contains("audit.signature.")) - start);
            });
            verifier.Reconcile(new Dictionary<Guid, string> { [_job.Id] = "Successful" });
            Assert.Equal(kind, verifier.Findings.SingleOrDefault()?.Kind);
            if (kind != null) Assert.Contains(id, verifier.Findings[0].Message);
        }
        Without(0, "missing");
        // Nothing names the last chain. The guide says so.
        Without(1, null);

        // Another job in the same process starts without a link.
        Assert.Null(_job.For(Guid.NewGuid()).Run(Steps(1)));
        Assert.Single(_job.Records, record => record.TryGetProperty(AuditChain.Before, out _));
        Assert.Empty(_job.Verify().Findings);
    }

    /// <summary>Other packages report through the same run. Only security records belong to the chain.</summary>
    [Fact]
    public void ARunSummaryACustomSpanAndASplunkEventStayOutOfTheChain()
    {
        var other = new RecordReceiver();
        var root = new Sequence
        {
            Activities =
            {
                new StartSpan
                {
                    Name = Canary,
                    Activities = { new StartProcess(), new AddSpanEvent { EventName = Canary }, new WriteAiAuditRecord { Outcome = AiCallOutcome.Completed, Model = "demo-model" } }
                },
                new SendSplunkEvent { EventName = "AccessApproved" }
            }
        };
        var spans = new SpanReceiver();
        var job = new WorkflowInvoker(root).UseSuperExtensions(root, [new AuditTrailExtension(_job.Settings()), new RunSummaryExtension(), other, spans]);
        job.Extensions.Add(_job.Runtime);
        job.Invoke(TrailJob.Limit);

        Assert.Contains(TelemetrySchema.Prefix + "job.summary", other.Kinds);
        Assert.Contains(Canary, spans.Names);
        Assert.Equal(["process.start", "ai.call"], _job.Kinds.Where(kind => !kind.StartsWith("audit.") && !kind.StartsWith("run.")));
        Assert.DoesNotContain(_job.Store.Lines, line => line.Contains(Canary) || line.Contains("job.summary"));
        Assert.Empty(_job.Verify().Findings);
    }

    /// <summary>The trail and the forwarder keep the same calls. The counter must see each of them once.</summary>
    [Fact]
    public void AnAiCallCountsOnceAndItsBudgetAndUsageAreInTheChain()
    {
        WriteAiAuditRecord Call() => new() { Outcome = AiCallOutcome.Completed, Model = "demo-model", InputTokens = new(400L), Cost = new(0.25m), CostCurrency = new("USD") };
        _job.ProjectSettings[GovernanceSettingKeys.AiBudget] = """{"job":{"cost":{"USD":0.3}}}""";
        string events = Path.Combine(Path.GetDirectoryName(_job.Folder)!, "events");
        AiUsageExtension counter;
        SecurityEventForwarder forwarder;
        Environment.SetEnvironmentVariable("SUPER_SIEM_ENABLED", "true");
        Environment.SetEnvironmentVariable("SUPER_SIEM_FILE_DIRECTORY", events);
        try { using (new RuntimeScope(_job.Runtime, new RunConfiguration(_job.Runtime.Settings, runtime: _job.Runtime))) (counter, forwarder) = (new(), new()); }
        finally
        {
            Environment.SetEnvironmentVariable("SUPER_SIEM_ENABLED", null);
            Environment.SetEnvironmentVariable("SUPER_SIEM_FILE_DIRECTORY", null);
        }
        var root = new Sequence { Activities = { Call(), Call() } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [new AuditTrailExtension(_job.Settings()), forwarder, counter],
            projectSettings: new RunConfiguration(_job.Runtime.Settings, runtime: _job.Runtime));
        invoker.Extensions.Add(_job.Runtime);
        invoker.Invoke(TrailJob.Limit);

        Assert.Equal([AuditChain.Started, "run.started", "ai.call", "ai.budget", "ai.call", "ai.usage", "run.completed", AuditChain.Sealed], _job.Kinds);
        var budget = _job.Records.Single(record => record.Kind() == "ai.budget");
        Assert.Equal((0.3m, 0.5m), (budget.GetProperty(SecurityRecord.Ai + "budget_limit").GetDecimal(), budget.GetProperty(SecurityRecord.Ai + "budget_used").GetDecimal()));
        var usage = _job.Records.Single(record => record.Kind() == "ai.usage");
        Assert.Equal((2, 800, 0.5m, true), (usage.GetProperty(RunAiCalls).GetInt32(), usage.GetProperty(RunAiInputTokens).GetInt32(),
            usage.GetProperty(RunAiCostPrefix + "usd").GetDecimal(), usage.GetProperty(RunAiBudgetUsedUp).GetBoolean()));
        // The forwarder has the same records under the same IDs.
        var forwarded = Directory.GetFiles(events, "*.jsonl").SelectMany(File.ReadLines).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        static string[] Ids(IEnumerable<JsonElement> records) => [.. records.Where(record => record.Kind()!.StartsWith("ai.")).Select(record => record.Text(AuditChain.RecordId)!)];
        Assert.Equal(Ids(_job.Records), Ids(forwarded));
        Assert.Empty(_job.Verify().Findings);
    }

    private sealed class RecordReceiver : IActivityExtension, IRunRecordSink
    {
        internal List<string> Kinds { get; } = [];
        public string Name => "Records";
        public bool AppliesTo(Activity activity) => false;
        public void EnqueueRecord(SinkEvent record) => Kinds.Add(record.Name);
    }

    private sealed class SpanReceiver : ISpanSink
    {
        internal List<string> Names { get; } = [];
        public string Name => "Spans";
        public bool AppliesTo(Activity activity) => false;
        bool ISpanSink.AcceptsSpans => true;
        void ISpanSink.OnSpan(SpanRecord span) => Names.Add(span.Name);
        void ISpanSink.FlushSpans() { }
    }

    [Fact]
    public void NothingIsRecordedWhileTheTrailIsOff()
    {
        var trail = new AuditTrailExtension(AuditTrailSettings.Off);
        Assert.Equal(WorkflowEvents.None, trail.Subscriptions);
        Assert.False(trail.CapturesArguments);
        Assert.Null(_job.Run(new StartProcess(), AuditTrailSettings.Off));
        Assert.Empty(_job.Store.Segments);
        Assert.False(Directory.Exists(_job.Folder));
    }
}
