using System.Activities;
using System.Activities.Presentation.ViewState;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class RecorderTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task RebindingClearsEarlierRecordingsEvenWhenAListenerKeepsEveryContext()
    {
        var reports = new ConcurrentQueue<string>();
        var recorder = FlightRecorderExtension.CreateTestProfile(reports.Enqueue, captureArguments: true);
        var bindings = new ConcurrentBag<RunContext>();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() =>
        {
            var listener = new RetainBindings(recorder);
            var root = new Sequence
            {
                Activities =
                {
                    new Step { DisplayName = "Earlier", Input = "earlier-canary-" + i },
                    new SuperInitialize { AdditionalEvents = WorkflowEvents.Faults | WorkflowEvents.Lifecycle },
                    new Step { DisplayName = "Bound " + i }
                }
            };
            new WorkflowInvoker(root).UseSuperExtensions(root, [recorder, listener], captureArguments: true).Invoke(Limit);
            Assert.True(listener.Seen.Count >= 2);
            Assert.True(listener.ObservedRecording);
            Assert.Single(listener.Seen.Select(context => context.WorkflowInstanceId).Distinct());
            foreach (var binding in listener.Seen) bindings.Add(binding);
        })));
        Assert.All(bindings, run => Assert.False(recorder.HasRecording(run)));
        Assert.Equal(8, reports.Count);
        Assert.All(reports, report => Assert.DoesNotContain("earlier-canary-", report));
        for (int i = 0; i < 8; i++) Assert.Single(reports, report => report.Contains("Bound " + i));
    }

    private sealed class RetainBindings(FlightRecorderExtension recorder) : IActivityExtension
    {
        public string Name => "Retained context probe";
        public bool AppliesTo(Activity activity) => true;
        public bool CapturesArguments => false;
        internal HashSet<RunContext> Seen { get; } = new();
        internal bool ObservedRecording { get; private set; }
        public void OnActivityStarted(ExtensionExecutionContext context)
        {
            Seen.Add(context.Run);
            if (context.Activity.Name == "Earlier") ObservedRecording = recorder.HasRecording(context.Run);
        }
    }

    [Theory]
    [InlineData("Summary")]
    [InlineData("Off")]
    [InlineData("Errors")]
    public void SyntheticFaultMarkersRespectTheSourceRule(string level)
    {
        var recorder = new FlightRecorderExtension(new RecorderSettings
        {
            Enabled = true, Targets = FlightTarget.Sinks
        });
        var receiver = new Receiver();
        var settings = new RunConfiguration(inputs: new()
        {
            [SuperExtensionsSettingKeys.ActivityRules] =
                $$"""[{"displayName":"Sensitive step","level":"{{level}}"}]"""
        });
        var root = new Sequence
        {
            DisplayName = "Visible parent",
            Activities = { new Fail(new InvalidOperationException()) { DisplayName = "Sensitive step" } }
        };
        var job = new WorkflowInvoker(root).UseSuperExtensions(root, [recorder, receiver], projectSettings: settings);
        Assert.Throws<InvalidOperationException>(() => job.Invoke(Limit));
        string text = Assert.Single(receiver.Snapshots).Properties["Record"];
        Assert.Contains("Visible parent", text);
        Assert.Equal(level == "Errors", text.Contains("Sensitive step"));
    }

    [Fact]
    public void TheProjectTestProfileKeepsTheWholeRunAndPublishesNothing()
    {
        Assert.Same(RecorderSettings.Off, RecorderSettings.Read(Project(false)));
        var settings = RecorderSettings.Read(Project(true));
        Assert.True(settings is { Enabled: true, WholeRun: true, Arguments: false, Targets: FlightTarget.None });
        Assert.Equal((10_000, 4 * 1024 * 1024), (settings.Count, settings.Bytes));
        // The switch of the recorder adds its targets, and an explicit limit wins.
        settings = RecorderSettings.Read(Project(true, new() { [RecorderSettings.Prefix + "Enabled"] = "true",
            [RecorderSettings.Prefix + "MaxTransitions"] = "7" }));
        Assert.True(settings is { WholeRun: true, Targets: FlightTarget.RobotLog, Count: 7 });
        Assert.False(RecorderSettings.Read(Project(false, new() { [RecorderSettings.Prefix + "Enabled"] = "true" })).WholeRun);

        static RunConfiguration Project(bool test, Dictionary<string, string>? inputs = null) =>
            new(new ProjectReader(test), inputs: inputs, environment: _ => null, machine: () => new Dictionary<string, string>());
    }

    private sealed class ProjectReader(bool test) : UiPath.Activities.Api.Base.IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value)
        {
            bool found = key == SuperExtensionsSettingKeys.TestProfile && typeof(T) == typeof(bool);
            value = found ? (T)(object)test : default!;
            return found;
        }
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    public void AHiddenActivityMakesATestRecordingIncomplete(bool wholeRun, int dropped)
    {
        var recorder = new FlightRecorderExtension(new RecorderSettings { Enabled = true, Targets = FlightTarget.Sinks, WholeRun = wholeRun });
        var receiver = new Receiver();
        var settings = new RunConfiguration(inputs: new()
        {
            [SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"Hidden step","level":"Off"}]"""
        });
        var root = new Sequence
        {
            Activities = { new Sequence { DisplayName = "Hidden step" }, new Fail(new InvalidOperationException()) { DisplayName = "Shown" } }
        };
        Assert.Throws<InvalidOperationException>(() =>
            new WorkflowInvoker(root).UseSuperExtensions(root, [recorder, receiver], projectSettings: settings).Invoke(Limit));
        using var json = JsonDocument.Parse(Assert.Single(receiver.Snapshots).Properties["Record"]);
        Assert.Equal(dropped, json.RootElement.GetProperty("dropped"u8).GetInt64());
        // Zero does not mean that an ordinary recording has every step.
        Assert.False(json.RootElement.GetProperty("complete"u8).GetBoolean());
        Assert.DoesNotContain("Hidden step", json.RootElement.GetRawText());
    }

    private sealed class LongTextsOfAnActivityWithALongName : LongTexts { }

    private sealed class LongTexts<T> : LongTexts { }

    private class LongTexts : CodeActivity
    {
        public InArgument<string> First { get; set; } = new();
        public InArgument<string> Second { get; set; } = new();
        protected override void Execute(CodeActivityContext context) { }
    }

    [Theory]
    [InlineData(200, false)]
    [InlineData(20, true)]
    public void AShortenedNameMakesATestRecordingIncomplete(int length, bool complete)
    {
        string? json = null;
        var recorder = FlightRecorderExtension.CreateTestProfile(text => json = text, maxBytes: 4096, captureArguments: true);
        // The two texts need more than the limit once they are JSON.
        var root = new LongTexts { DisplayName = new string('a', length), First = new string('"', 512), Second = new string('"', 512) };
        new WorkflowInvoker(root).UseSuperExtensions(root, [recorder], captureArguments: true).Invoke(Limit);
        using var document = JsonDocument.Parse(json!);
        Assert.Contains(document.RootElement.GetProperty("transitions"u8).EnumerateArray(), step => step.GetProperty("displayName"u8).GetString()!.Length == Math.Min(length, 64));
        Assert.Equal((0, complete), (document.RootElement.GetProperty("dropped"u8).GetInt64(), document.RootElement.GetProperty("complete"u8).GetBoolean()));
    }

    // Check Activity Runs looks at the type of a step that has no designer ID.
    [Theory]
    [InlineData(false, 4 * 1024 * 1024, true)]
    [InlineData(false, 4096, false)]
    // Only the names of the type arguments are cut.
    [InlineData(true, 4096, true)]
    public void ACutTypeNameMakesATestRecordingIncomplete(bool generic, int bytes, bool complete)
    {
        string? json = null;
        var recorder = FlightRecorderExtension.CreateTestProfile(text => json = text, maxBytes: bytes, captureArguments: true);
        LongTexts root = generic ? new LongTexts<string>() : new LongTextsOfAnActivityWithALongName();
        root.DisplayName = "a";
        (root.First, root.Second) = (new string('"', 512), new string('"', 512));
        new WorkflowInvoker(root).UseSuperExtensions(root, [recorder], captureArguments: true).Invoke(Limit);
        using var document = JsonDocument.Parse(json!);
        Assert.Equal((0, complete), (document.RootElement.GetProperty("dropped"u8).GetInt64(), document.RootElement.GetProperty("complete"u8).GetBoolean()));
        Assert.Contains(document.RootElement.GetProperty("transitions"u8).EnumerateArray(),
            step => step.GetProperty("activityType"u8).GetString()!.Length == 64 == (bytes == 4096) && step.GetProperty("displayName"u8).GetString() == "a");
    }

    [Theory]
    [InlineData(256, 128, 4 * 1024 * 1024, true)]
    [InlineData(257, 1, 4 * 1024 * 1024, false)]
    [InlineData(1, 129, 4 * 1024 * 1024, false)]
    // The two texts need more than the smallest limit once they are JSON.
    [InlineData(64, 64, 4096, true)]
    [InlineData(65, 1, 4096, false)]
    [InlineData(1, 65, 4096, false)]
    public void ANameOrDesignerIdThatDoesNotFitMakesATestRecordingIncomplete(int name, int id, int bytes, bool complete)
    {
        string? json = null;
        var recorder = FlightRecorderExtension.CreateTestProfile(text => json = text, maxBytes: bytes, captureArguments: true);
        var root = new LongTexts { DisplayName = new string('a', name), First = new string('"', 512), Second = new string('"', 512) };
        WorkflowViewState.SetIdRef(root, new string('b', id));
        new WorkflowInvoker(root).UseSuperExtensions(root, [recorder], captureArguments: true).Invoke(Limit);
        using var document = JsonDocument.Parse(json!);
        Assert.Equal((0, complete), (document.RootElement.GetProperty("dropped"u8).GetInt64(), document.RootElement.GetProperty("complete"u8).GetBoolean()));
        Assert.Contains(document.RootElement.GetProperty("transitions"u8).EnumerateArray(),
            step => step.GetProperty("reduced"u8).GetBoolean() == (bytes == 4096 || !complete) && step.GetProperty("displayName"u8).GetString()!.StartsWith('a'));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ARecordingOfAPartOfTheWorkflowIsIncomplete(bool part, bool complete)
    {
        string? json = null;
        var tracked = new Sequence { DisplayName = "Tracked", Activities = { new Sequence { DisplayName = "Inside" } } };
        var root = new Sequence { Activities = { new Sequence { DisplayName = "Outside" }, tracked } };
        new WorkflowInvoker(root).UseSuperExtensions(part ? tracked : root, [FlightRecorderExtension.CreateTestProfile(text => json = text)]).Invoke(Limit);
        using var document = JsonDocument.Parse(json!);
        // The host chose the part, so the steps outside it are not lost. A test must still not take them for steps that never ran.
        Assert.Equal((0, complete), (document.RootElement.GetProperty("dropped"u8).GetInt64(), document.RootElement.GetProperty("complete"u8).GetBoolean()));
        Assert.Contains("Inside", json);
        Assert.Equal(!part, json!.Contains("Outside"));
    }

    [Fact]
    public void FaultedCompletionWithoutSourcePublishesOnce()
    {
        var recorder = new FlightRecorderExtension(new RecorderSettings
        {
            Enabled = true, Targets = FlightTarget.Sinks
        });
        var receiver = new Receiver();
        using var owner = new ExtensionDispatchTrackingParticipant(new Sequence(), false,
            ExtensionRegistry.ForHost([recorder, receiver]));
        using var scope = new RuntimeScope(null, dispatcher: owner);
        var end = new RunCompletedEvent(owner.ContextFor(Guid.NewGuid()), DateTime.UtcNow, 47, RunOutcome.Faulted);
        recorder.OnRunCompleted(end);
        recorder.OnRunCompleted(end);
        using var json = JsonDocument.Parse(Assert.Single(receiver.Snapshots).Properties["Record"]);
        Assert.Equal("faulted", json.RootElement.GetProperty("reason"u8).GetString());
    }

    [Fact]
    public void DesignerIdsAreReportedOnlyWhenRetainedByTheHost()
    {
        Assert.Null(WorkflowViewState.GetIdRef(new Sequence()));
        using var xaml = new StringReader("""
            <Sequence xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                xmlns:sap2010="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation"
                mc:Ignorable="sap2010">
              <Sequence DisplayName="First" sap2010:WorkflowViewState.IdRef="Sequence_23"/>
              <Sequence DisplayName="Second"/>
            </Sequence>
            """);
        var root = ActivityXamlServices.Load(xaml);
        var reports = new List<string>();
        var recorder = FlightRecorderExtension.CreateTestProfile(reports.Add);
        new WorkflowInvoker(root).UseSuperExtensions(root, [recorder]).Invoke(Limit);
        using var snapshot = JsonDocument.Parse(Assert.Single(reports));
        var steps = snapshot.RootElement.GetProperty("transitions"u8);
        Assert.Equal(2, steps.EnumerateArray().Count(step => step.GetProperty("idRef"u8).GetString() == "Sequence_23"));
        Assert.All(steps.EnumerateArray().Where(step => step.GetProperty("displayName"u8).GetString() == "Second"),
            step => Assert.Null(step.GetProperty("idRef"u8).GetString()));
    }

    [Fact]
    public void TypeNameDetectorsApplyToReadsFilesAndSinksIncludingTheFinalFaultMarker()
    {
        var folder = FlightFilesTests.TemporaryFolder();
        try
        {
            var recorder = new FlightRecorderExtension(new RecorderSettings
            {
                Enabled = true, Directory = folder.FullName,
                Targets = FlightTarget.File | FlightTarget.Sinks
            });
            var receiver = new Receiver();
            var settings = new RunConfiguration(inputs: new()
            {
                [SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"drop","patterns":["RecorderTests"]}"""
            });
            var json = new Variable<string>();
            var reports = new List<string>();
            var root = new Sequence
            {
                Variables = { json },
                Activities =
                {
                    new Step { DisplayName = "Check fee" },
                    new GetFlightRecorder { Json = json },
                    new AddToCollection<string>
                    {
                        Collection = new InArgument<ICollection<string>>(_ => reports), Item = json
                    },
                    new Fail(new InvalidOperationException()) { DisplayName = "Submit" }
                }
            };
            var job = new WorkflowInvoker(root).UseSuperExtensions(root, [recorder, receiver], projectSettings: settings);
            Assert.Throws<InvalidOperationException>(() => job.Invoke(Limit));
            string read = Assert.Single(reports);
            string file = File.ReadAllText(Assert.Single(folder.GetFiles()).FullName).TrimEnd();
            string sent = Assert.Single(receiver.Snapshots).Properties["Record"];
            Assert.Equal(file, sent);
            foreach (var report in new[] { read, file, sent })
            {
                Assert.DoesNotContain("RecorderTests", report);
                using var document = JsonDocument.Parse(report);
                var steps = document.RootElement.GetProperty("transitions"u8).EnumerateArray().ToArray();
                Assert.Contains(steps, step => step.GetProperty("displayName"u8).GetString() == "Check fee");
                Assert.All(steps.Where(step => step.GetProperty("displayName"u8).GetString() is "Check fee" or "Submit"),
                    step => Assert.Equal(ValueRedaction.RedactedValue, step.GetProperty("activityType"u8).GetString()));
                if (report != read) Assert.Equal("Submit", steps[^1].GetProperty("displayName"u8).GetString());
            }
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void OneFaultReachesBothTargetsOnceAndEndsWithTheOriginalSource()
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var recorder = new FlightRecorderExtension(new RecorderSettings
        {
            Enabled = true, Count = 5, Arguments = true,
            Targets = FlightTarget.RobotLog | FlightTarget.Sinks
        });
        var receiver = new Receiver();
        var error = new InvalidOperationException("private-error-canary");
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize { AdditionalEvents = WorkflowEvents.Faults | WorkflowEvents.Lifecycle },
                new Step { DisplayName = "Check order", Input = "sensitive argument text" },
                new Sequence { Activities = { new Fail(error) { DisplayName = "Find invoice" } } }
            }
        };
        var job = new WorkflowInvoker(root).UseSuperExtensions(root, [recorder, receiver], captureArguments: true);
        job.Extensions.Add(runtime);
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => job.Invoke(Limit)));

        var entry = Assert.Single(((RecordingExecutorRuntime)runtime).Messages, m => m.Contains("Flight recorder "));
        Assert.Contains("Find invoice", entry);
        Assert.DoesNotContain("private-error-canary", entry);
        Assert.DoesNotContain("sensitive argument text", entry);
        Assert.True(Encoding.UTF8.GetByteCount(entry) <= 4096);
        var item = Assert.Single(receiver.Snapshots);
        Assert.Equal(Recording.Kind, item.Name);
        string text = item.Properties["Record"];
        Assert.DoesNotContain("private-error-canary", text);
        using var snapshot = JsonDocument.Parse(text);
        var json = snapshot.RootElement;
        Assert.Equal(item.Properties[TelemetryConventions.WorkflowInstanceId], json.GetProperty("workflowInstanceId"u8).GetString());
        var transitions = json.GetProperty("transitions"u8);
        Assert.Equal(5, transitions.GetArrayLength());
        Assert.True(json.GetProperty("dropped"u8).GetInt64() > 0);
        Assert.Equal("Find invoice", transitions[4].GetProperty("displayName"u8).GetString());
        Assert.Equal("Faulted", transitions[4].GetProperty("state"u8).GetString());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void RecordingRespectsItsOwnOptInAndTheWorkflowCapturePolicy(bool capture, bool host)
    {
        var reports = new List<string>();
        var recorder = FlightRecorderExtension.CreateTestProfile(reports.Add, captureArguments: capture);
        var root = new Sequence
        {
            Activities =
            {
                new Step { DisplayName = "Public", Input = "visible-order", Password = "private-password" },
                new Step { DisplayName = "Private step", Private = true, Input = "private-flag" },
                new Step { DisplayName = "Private: from project", Input = "private-pattern" },
                new Step { DisplayName = "Fetch password", Input = "private-excluded" }
            }
        };
        new WorkflowInvoker(root).UseSuperExtensions(root, [recorder], captureArguments: host).Invoke(Limit);
        string result = Assert.Single(reports);
        Assert.Equal(capture && host, result.Contains("visible-order"));
        Assert.DoesNotContain("private-", result);
        using var json = JsonDocument.Parse(result);
        var transitions = json.RootElement.GetProperty("transitions"u8);
        Assert.Equal(0, json.RootElement.GetProperty("dropped"u8).GetInt64());
        Assert.Equal("test", json.RootElement.GetProperty("reason"u8).GetString());
        foreach (var name in new[] { "Public", "Private step", "Private: from project", "Fetch password" })
        {
            var pair = transitions.EnumerateArray().Where(step => step.GetProperty("displayName"u8).GetString() == name).ToArray();
            Assert.Equal(2, pair.Length);
            Assert.Equal("Executing", pair[0].GetProperty("state"u8).GetString());
            Assert.Equal("Closed", pair[1].GetProperty("state"u8).GetString());
            Assert.True(pair[1].GetProperty("durationMs"u8).GetDouble() >= 0);
            if (name != "Public") Assert.All(pair, step => Assert.Empty(step.GetProperty("arguments"u8).EnumerateObject()));
        }
    }

    [Fact]
    public void HealthyRunNeverWritesEvenIfAnotherExtensionRequestsCapture()
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var receiver = new Receiver();
        var root = new Sequence { Activities = { new SuperInitialize(), new Step { Input = "private-text" } } };
        var job = new WorkflowInvoker(root).UseSuperExtensions(root,
            [new FlightRecorderExtension(new RecorderSettings
            {
                Enabled = true, Targets = FlightTarget.RobotLog | FlightTarget.Sinks
            }), receiver], captureArguments: true);
        job.Extensions.Add(runtime);
        job.Invoke(Limit);
        Assert.Empty(receiver.Snapshots);
        Assert.DoesNotContain(((RecordingExecutorRuntime)runtime).Messages, text => text.Contains("Flight recorder "));
    }

    [Fact]
    public void FailedSinkCannotSuppressAnotherTargetOrFailTheJob()
    {
        var settings = new RecorderSettings { Enabled = true, Targets = FlightTarget.Sinks };
        var receiver = new Receiver();
        var written = new Variable<bool>();
        var output = new List<bool>();
        var root = new Sequence
        {
            Variables = { written },
            Activities =
            {
                new Step { Input = "private-value" },
                new FlushFlightRecorder { Written = written },
                new AddToCollection<bool> { Collection = new InArgument<ICollection<bool>>(_ => output), Item = written }
            }
        };
        new WorkflowInvoker(root).UseSuperExtensions(root,
            [new FlightRecorderExtension(settings), new Broken(), receiver], captureArguments: true).Invoke(Limit);
        Assert.True(Assert.Single(output));
        string report = Assert.Single(receiver.Snapshots).Properties["Record"];
        Assert.DoesNotContain("private-value", report);
        Assert.Contains("\"reason\":\"manual\"", report);
    }

    [Fact]
    public async Task ReusingOneHostRegistrationNeverMixesConcurrentRuns()
    {
        var results = new ConcurrentQueue<string>();
        var shared = FlightRecorderExtension.CreateTestProfile(results.Enqueue, maxTransitions: 3);
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(() =>
        {
            var root = new Sequence { Activities = { new Step { DisplayName = "Worker-" + i } } };
            new WorkflowInvoker(root).UseSuperExtensions(root, [shared]).Invoke(Limit);
        })));
        Assert.Equal(12, results.Count);
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>();
        foreach (var result in results)
        {
            using var json = JsonDocument.Parse(result);
            Assert.True(ids.Add(json.RootElement.GetProperty("workflowInstanceId"u8).GetGuid()));
            var items = json.RootElement.GetProperty("transitions"u8);
            Assert.Equal(3, items.GetArrayLength());
            var worker = items[0].GetProperty("displayName"u8).GetString()!;
            Assert.Equal(worker, items[1].GetProperty("displayName"u8).GetString());
            Assert.True(names.Add(worker));
        }
    }

    [Fact]
    public void ClippedNamesIndicateDetailLossEvenWithSpaceInTheBuffer()
    {
        var reports = new List<string>();
        var step = new Step { DisplayName = new string('a', 300) };
        var recorder = FlightRecorderExtension.CreateTestProfile(reports.Add);
        new WorkflowInvoker(step).UseSuperExtensions(step, [recorder]).Invoke(Limit);
        using var snapshot = JsonDocument.Parse(Assert.Single(reports));
        var first = snapshot.RootElement.GetProperty("transitions"u8)[0];
        Assert.Equal(256, first.GetProperty("displayName"u8).GetString()!.Length);
        Assert.True(first.GetProperty("reduced"u8).GetBoolean());
    }

    [Fact]
    public void LongUnicodeNamesCannotOverflowTheRobotSummaryOrBreakJson()
    {
        var sink = new Receiver();
        var recorder = new FlightRecorderExtension(new RecorderSettings
        {
            Enabled = true, Targets = FlightTarget.Sinks, Bytes = 4096
        });
        var root = new Sequence();
        for (int i = 0; i < 50; i++) root.Activities.Add(new Step { DisplayName = new string('界', 1024) });
        root.Activities.Add(new FlushFlightRecorder());
        new WorkflowInvoker(root).UseSuperExtensions(root, [recorder, sink]).Invoke(Limit);
        var text = Assert.Single(sink.Snapshots).Properties["Record"];
        Assert.True(Encoding.UTF8.GetByteCount(text) <= 4096);
        using var json = JsonDocument.Parse(text);
        int count = json.RootElement.GetProperty("count"u8).GetInt32();
        long dropped = json.RootElement.GetProperty("dropped"u8).GetInt64();
        Assert.True(count > 0);
        Assert.True(dropped > 0);
        string summary = FlightRecorderExtension.Summary(new(text, count, dropped));
        Assert.True(Encoding.UTF8.GetByteCount(summary) <= 4000);
    }

    [Fact]
    public void ASecretThatAStepReadIsMaskedInARecording()
    {
        const string secret = "vault-canary-value";
        var token = new Variable<string>();
        var reports = new List<string>();
        var root = new Sequence
        {
            Variables = { token },
            Activities = { new ReadToken { Value = secret, Token = token }, new Step { Input = new(context => "Bearer:" + token.Get(context)) } }
        };
        new WorkflowInvoker(root).UseSuperExtensions(root, [FlightRecorderExtension.CreateTestProfile(reports.Add, captureArguments: true)],
            captureArguments: true, Rules(ValueRedaction.DefaultMaxLength)).Invoke(Limit);
        string report = Assert.Single(reports);
        Assert.Contains("Bearer:[redacted:secret]", report);
        Assert.DoesNotContain(secret, report);
    }

    // A workflow often reads a password after the steps that show what went wrong.
    [Theory]
    [InlineData(ValueRedaction.DefaultMaxLength, false)]
    [InlineData(40, false)]
    // A name that was cut can hold a part of the value. Nothing tells which of the shortened steps has one.
    [InlineData(ValueRedaction.DefaultMaxLength, true)]
    public void TheHistoryIsCheckedAgainAfterAStepReadASecret(int limit, bool longName)
    {
        const string secret = "vault-canary-value";
        var reports = new List<string>();
        var root = new Sequence
        {
            Activities =
            {
                new Step { DisplayName = "Count", Input = "3 invoices" }, new Step { DisplayName = "Use " + secret },
                new Step { DisplayName = "Open", Input = "\"" + secret + "\"" }, new Step { DisplayName = "Long", Input = new string('a', Math.Min(limit, 512) - 5) + secret },
                new Step { DisplayName = longName ? new string('a', 250) + secret : "Next" }, new ReadToken { Value = secret }, new Step { DisplayName = "Later", Input = "Bearer:" + secret }
            }
        };
        new WorkflowInvoker(root).UseSuperExtensions(root, [FlightRecorderExtension.CreateTestProfile(reports.Add, captureArguments: true)],
            captureArguments: true, Rules(limit)).Invoke(Limit);
        using var report = JsonDocument.Parse(Assert.Single(reports));
        Assert.DoesNotContain("vault", report.RootElement.GetRawText());
        Assert.Equal(longName ? 6 : 2, report.RootElement.GetProperty("dropped"u8).GetInt64());
        Assert.False(report.RootElement.GetProperty("complete"u8).GetBoolean());
        var steps = report.RootElement.GetProperty("transitions"u8).EnumerateArray().Where(step => step.GetProperty("state"u8).GetString() == "Closed")
            .ToDictionary(step => step.GetProperty("displayName"u8).GetString()!);
        Assert.Equal(longName ? ["Count", "Open", "ReadToken", "Later", "Sequence"] : ["Count", "Open", "Long", "Next", "ReadToken", "Later", "Sequence"], steps.Keys);
        Assert.Equal("3 invoices", steps["Count"].GetProperty("arguments"u8).GetProperty("Input"u8).GetString());
        Assert.Equal("Bearer:[redacted:secret]", steps["Later"].GetProperty("arguments"u8).GetProperty("Input"u8).GetString());
        foreach (var step in new[] { "Open", "Long" }.Where(steps.ContainsKey).Select(name => steps[name]))
        {
            Assert.Empty(step.GetProperty("arguments"u8).EnumerateObject());
            Assert.True(step.GetProperty("reduced"u8).GetBoolean());
        }
        Assert.False(steps["Count"].GetProperty("reduced"u8).GetBoolean());
    }

    // The first filter leaves out an argument with such a name, too.
    [Fact]
    public void AnArgumentWhoseNameRepeatsALaterSecretLeavesTheHistory()
    {
        var reports = new List<string>();
        var root = new Sequence { Activities = { new System.Activities.Statements.Delay { Duration = TimeSpan.FromMilliseconds(1) }, new ReadToken { Value = "Duration" } } };
        new WorkflowInvoker(root).UseSuperExtensions(root, [FlightRecorderExtension.CreateTestProfile(reports.Add, captureArguments: true)],
            captureArguments: true, Rules(ValueRedaction.DefaultMaxLength)).Invoke(Limit);
        using var report = JsonDocument.Parse(Assert.Single(reports));
        var steps = report.RootElement.GetProperty("transitions"u8).EnumerateArray().Where(step => step.GetProperty("displayName"u8).GetString() == "Delay").ToArray();
        Assert.Equal(2, steps.Length);
        Assert.All(steps, step => Assert.Empty(step.GetProperty("arguments"u8).EnumerateObject()));
    }

    // The report ends with the failed step, also if a check in between removed it from the history.
    [Theory]
    [InlineData("Check fee", "Check fee")]
    [InlineData("Check vault-canary-value", "Check [redacted:secret]")]
    public void TheFailedStepIsInTheReportOnce(string name, string expected)
    {
        var reports = new List<string>();
        var root = new Fail(new InvalidOperationException()) { DisplayName = name };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [FlightRecorderExtension.CreateTestProfile(reports.Add), new LateReader()]);
        Assert.Throws<InvalidOperationException>(() => invoker.Invoke(Limit));
        using var report = JsonDocument.Parse(Assert.Single(reports));
        Assert.DoesNotContain("canary", report.RootElement.GetRawText());
        var steps = report.RootElement.GetProperty("transitions"u8).EnumerateArray().ToArray();
        Assert.Equal("Faulted", steps[^1].GetProperty("state"u8).GetString());
        Assert.Equal(expected, steps[^1].GetProperty("displayName"u8).GetString());
        Assert.Single(steps, step => step.GetProperty("state"u8).GetString() == "Faulted");
    }

    // Reads a password as soon as a step has failed.
    private sealed class LateReader : IActivityExtension
    {
        public string Name => "Late reader";
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityClosed(ExtensionExecutionContext context) => RuntimeScope.Dispatcher!.Configuration!.Secrets.Add("vault-canary-value");
    }

    // A test that needs every step would otherwise fail in each workflow that reads a password.
    [Fact]
    public void ASecretThatNoStepRepeatsLeavesTheRecordingComplete()
    {
        var reports = new List<string>();
        var root = new Sequence
        {
            Activities = { new Step { Input = "3 invoices" }, new ReadToken { Value = "vault-canary-value" }, new Step { Input = "4 invoices" }, new ReadToken { Value = "another-canary" } }
        };
        new WorkflowInvoker(root).UseSuperExtensions(root, [FlightRecorderExtension.CreateTestProfile(reports.Add, captureArguments: true)],
            captureArguments: true, Rules(ValueRedaction.DefaultMaxLength)).Invoke(Limit);
        using var report = JsonDocument.Parse(Assert.Single(reports));
        Assert.True(report.RootElement.GetProperty("complete"u8).GetBoolean());
        Assert.Equal((10, 0L), (report.RootElement.GetProperty("count"u8).GetInt32(), report.RootElement.GetProperty("dropped"u8).GetInt64()));
        Assert.DoesNotContain("canary", report.RootElement.GetRawText());
    }

    private static RunConfiguration Rules(int limit) => new(inputs: new()
    {
        [SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"ReadToken","securityEvent":"secret.read"},{"displayName":"*","arguments":["Input","Duration"]}]""",
        [SuperExtensionsSettingKeys.MaxValueLength] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture)
    });

    private sealed class ReadToken : CodeActivity
    {
        internal string Value { get; init; } = "";
        public OutArgument<string> Token { get; set; } = new();
        protected override void Execute(CodeActivityContext context) => Token.Set(context, Value);
    }

    private sealed class Fail(Exception failure) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => throw failure;
    }

    private sealed class Step : CodeActivity
    {
        public InArgument<string> Input { get; set; } = new();
        public InArgument<string> Password { get; set; } = new();
        public bool Private { get; init; }
        protected override void Execute(CodeActivityContext context) { }
    }

    private sealed class Receiver : IActivityExtension, IRunRecordSink
    {
        internal List<SinkEvent> Snapshots { get; } = new();
        public string Name => "Recorder test receiver";
        public bool AppliesTo(Activity activity) => false;
        public bool CapturesArguments => true;
        public void EnqueueRecord(SinkEvent record) => Snapshots.Add(record);
    }

    private sealed class Broken : IActivityExtension, IRunRecordSink
    {
        public string Name => "Failing receiver";
        public bool AppliesTo(Activity activity) => false;
        public void EnqueueRecord(SinkEvent record) => throw new InvalidOperationException("receiver failure");
    }
}
