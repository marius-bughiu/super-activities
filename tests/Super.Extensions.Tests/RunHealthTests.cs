using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions.Tests;

public sealed class RunHealthTests
{
    private const string Secret = "private-example-value";

    [Theory]
    [InlineData(null, false)]
    [InlineData("true", false)]
    [InlineData("1", true)]
    public void OneStartupPerActivationAndDebugRequiresExplicitOptIn(string? value, bool verbose)
    {
        using var debug = new EnvironmentSetting("SUPER_DIAGNOSTICS", value);
        var root = new Sequence { Activities = { new SuperInitialize(), new SuperInitialize() } };
        var log = Invoke(root, new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] =
                $$"""{"id":"orders-v2","patterns":["{{Secret}}"]}"""
        });

        var startup = Startup(log);
        Assert.EndsWith("[SUPER-D001]", startup);
        Assert.Contains(SuperAttacher.RuntimeFingerprint(), startup);
        Assert.Contains("path=Provider binding=initial status=Attached", startup);
        Assert.Contains("sinks=none", startup);
        Assert.Contains("sources=Project", startup);
        Assert.Contains("redactionId=orders-v2", startup);
        Assert.Contains("extension inventory:", startup);
        Assert.DoesNotContain(SuperExtensionsSettingKeys.RedactionPolicy, startup);
        Assert.DoesNotContain(log.Messages, line => line.Contains(Secret));
        Assert.EndsWith("[SUPER-D016]", Summary(log));
        var details = log.Entries.Where(entry => entry.Message.EndsWith("[SUPER-D017]"));
        if (verbose) Assert.Equal(TraceEventType.Verbose, Assert.Single(details).Level);
        else Assert.Empty(details);
    }

    [Fact]
    public void FallbackStatusSeesTheExistingBindingWithoutRegisteringWorkflowServices()
    {
        var snapshots = new List<SuperStatus>();
        var root = new Sequence
        {
            Activities =
            {
                new PassiveRead(snapshots),
                new AttachOnce(),
                new PassiveRead(snapshots),
                new FallbackInitialize(),
                new PassiveRead(snapshots)
            }
        };
        var log = Invoke(root);

        Assert.Null(snapshots[0].Attach);
        Assert.Null(snapshots[0].RedactionPolicyId);
        Assert.Null(snapshots[1].Attach); // Registration alone is not initialization.
        Assert.Equal("super-v1", snapshots[1].RedactionPolicyId);
        Assert.Equal(SuperAttachPath.Reflection, snapshots[2].Attach?.Path);
        Assert.Equal(SuperAttachState.Attached, snapshots[2].Attach?.State);
        Assert.EndsWith("[SUPER-D002]", Startup(log));
        Assert.EndsWith("[SUPER-D016]", Summary(log));
    }

    private sealed class PassiveRead(List<SuperStatus> snapshots) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) =>
            snapshots.Add(SuperExtensions.StatusForRun(context));
    }

    [Fact]
    public void OneDigitAssetDoesNotHideTheRuntimeFingerprintOrDeliveryCounts()
    {
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize
                {
                    Configuration = new InArgument<Dictionary<string, string>>(_ =>
                        new Dictionary<string, string> { { "PrivateLimit", "1" } })
                },
                new WriteMessage { Message = "ordinary" },
            }
        };
        using var healthy = new Destination("Healthy");
        var log = Invoke(root, new() { [SuperExtensionsSettingKeys.FailureThreshold] = "asset:PrivateLimit" },
            healthy);

        var startup = Startup(log);
        Assert.Contains(SuperAttacher.RuntimeFingerprint(), startup);
        Assert.Contains("redactionId=super-v1", startup);
        Assert.Contains("sources=Asset", startup);
        Assert.Contains("Healthy(accepted=1 exported=1 dropped=0 failed=0 pending=0)", Summary(log));
        Assert.DoesNotContain(log.Messages, line => line.Contains("PrivateLimit"));
    }

    [Fact]
    public void DisabledRunHasOneStartupEvenWithDebugAndRepeatedInitialization()
    {
        using var disabled = new EnvironmentSetting("SUPER_DISABLED", "true");
        using var debug = new EnvironmentSetting("SUPER_DIAGNOSTICS", "1");
        var root = new Sequence { Activities = { new SuperInitialize(), new SuperInitialize() } };
        var log = Invoke(root);

        var startup = Assert.Single(log.Messages);
        Assert.Contains("binding=initial status=Disabled", startup);
        Assert.Contains("sources=Environment", startup);
        Assert.EndsWith("[SUPER-D018]", startup);
    }

    [Fact]
    public void FailedConfigurationAndRetriesShareOneStartupAndRecoverWithoutLeakingTheAssetName()
    {
        var snapshots = new List<SuperStatus>();
        var root = new Sequence { Activities = { new SuperInitialize(), ReadStatus(snapshots) } };
        for (int i = 0; i < 6; i++) root.Activities.Add(new SuperInitialize());
        root.Activities.Add(new SuperInitialize
        {
            Configuration = new InArgument<Dictionary<string, string>>(_ =>
                new Dictionary<string, string> { { Secret, "[]" } })
        });
        root.Activities.Add(ReadStatus(snapshots));
        var log = Invoke(root, new() { [SuperExtensionsSettingKeys.ActivityRules] = $"asset:{Secret}" });

        var startup = Startup(log);
        Assert.EndsWith("[SUPER-D004]", startup);
        Assert.Contains("binding=initial status=Failed", startup);
        Assert.Equal(3, log.Messages.Count(line => line.EndsWith("[SUPER-D004]")));
        var recovered = Assert.Single(log.Messages, line => line.EndsWith("[SUPER-D001]"));
        Assert.Contains("recovered", recovered);
        Assert.Contains("status=Attached", Summary(log));
        Assert.DoesNotContain(log.Messages, line => line.Contains(Secret));
        Assert.Equal(SuperAttachState.Failed, snapshots[0].Attach?.State);
        Assert.True(snapshots[0].ConfigurationFailed);
        Assert.Null(snapshots[0].Attach?.Reason);
        Assert.Equal(SuperAttachState.Attached, snapshots[1].Attach?.State);
        Assert.False(snapshots[1].ConfigurationFailed);
        Assert.Equal(SuperAttachPath.Provider, snapshots[1].Attach?.Path);
    }

    [Fact]
    public void ReusingAHostExtensionDoesNotSilenceItsCaptureFailureOnLaterRuns()
    {
        var extension = new ThrowingExtension("Broken capability", FailAt.None) { ThrowOnCapturesArguments = true };
        var root = new Sequence { Activities = { new SuperInitialize() } };
        for (int i = 0; i < 2; i++)
        {
            var log = Invoke(root, null, extension);
            var warning = Assert.Single(log.Messages, line => line.EndsWith("[SUPER-D005]"));
            Assert.Contains("in CapturesArguments", warning);
            Assert.Contains("status=Attached", Startup(log));
        }
    }

    [Fact]
    public void ConfigurationAndAttachmentHaveSeparateBudgetsIncludingStartupAndLateFailures()
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var log = (RecordingExecutorRuntime)runtime;
        var run = new RunConfiguration(runtime: runtime, inputs: new()
        {
            [SuperExtensionsSettingKeys.AllowedExtensionTypes] = $"asset:{Secret}"
        });
        var failed = new SuperAttachStatus(SuperAttachState.Failed);
        run.Health.Start(failed, runtime, run, failure: "Invalid setting", configurationError: true);
        run.Bound = true;
        Assert.False(SuperExtensions.IsExtensionAllowed<Destination>(run));

        for (int i = 0; i < 8; i++)
        {
            run.Health.Start(failed, runtime, run, failure: "Invalid setting", configurationError: true);
            run.Health.Start(failed, runtime, run, failure: "Attachment failed");
        }

        Assert.Single(log.Messages, line => line.Contains("lookup failed"));
        Assert.Equal(3, log.Messages.Count(line => line.EndsWith("[SUPER-D004]")));
        Assert.Equal(3, log.Messages.Count(line => line.EndsWith("[SUPER-D003]")));
        Assert.DoesNotContain(log.Messages, line => line.Contains(Secret));
    }

    [Fact]
    public void StandaloneAllowListWarningsUseTheSuppliedWorkflowAcrossRepeatedChecks()
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var outer = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        using var scope = new RuntimeScope(outer, new RunConfiguration(runtime: outer));
        var run = new RunConfiguration(runtime: runtime, inputs: new()
        {
            [SuperExtensionsSettingKeys.AllowedExtensionTypes] = $"asset:{Secret}"
        });

        for (int i = 0; i < 9; i++) Assert.False(SuperExtensions.IsExtensionAllowed<Destination>(run));

        var messages = ((RecordingExecutorRuntime)runtime).Messages;
        Assert.Equal(3, messages.Count(line => line.EndsWith("[SUPER-D013]")));
        Assert.DoesNotContain(messages, line => line.Contains(Secret));
        Assert.Empty(((RecordingExecutorRuntime)outer).Messages);
    }

    [Fact]
    public void RepeatedAssetLookupFailuresAfterAttachWarnOnceAndLeaveTheInitialSnapshotIntact()
    {
        var snapshots = new List<SuperStatus>();
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), ReadStatus(snapshots), new FailedLookup(), ReadStatus(snapshots) }
        };
        var log = Invoke(root, new() { [FailedLookup.Key] = $"asset:{Secret}" });

        Assert.EndsWith("[SUPER-D001]", Startup(log));
        Assert.Single(log.Messages, line => line.EndsWith("[SUPER-D004]"));
        Assert.DoesNotContain(log.Messages, line => line.Contains(Secret));
        Assert.False(snapshots[0].ConfigurationFailed);
        Assert.True(snapshots[1].ConfigurationFailed);
        Assert.Equal(SuperAttachState.Attached, snapshots[1].Attach?.State);
    }

    [Fact]
    public void DispatcherErrorsUseTheConfiguredThresholdAndStillCountSuppressedReports()
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var run = new RunConfiguration(runtime: runtime);
        using var scope = new RuntimeScope(runtime, run);
        using var dispatcher = new ExtensionDispatchTrackingParticipant(new Sequence(), false, settings: run);
        run.Health.Observe(dispatcher);
        for (int i = 0; i < 12; i++)
            dispatcher.Failures.RecordDispatcherFailure("mapping", new InvalidOperationException());

        var log = (RecordingExecutorRuntime)runtime;
        Assert.Equal(10, log.Messages.Count(line => line.EndsWith("[SUPER-D007]")));
        Assert.Single(log.Messages, line => line.Contains("Further dispatcher errors"));
        var status = run.Health.Snapshot(run);
        Assert.Equal(12, status.DispatcherErrors);
        Assert.Empty(status.DisabledExtensions);
    }

    [Fact]
    public void SummaryIncludesSuppressedErrorsAndDisabledExtensionsWhileHealthySinkKeepsExporting()
    {
        using var healthy = new Destination("Healthy");
        // One successful call interrupts the streak. Three failures are counted before
        // the breaker opens even though the threshold only permits two warnings.
        var broken = new ThrowingExtension("Broken", FailAt.OnActivityStarted, call => call != 2);
        var root = new Sequence { Activities = { new SuperInitialize() } };
        for (int i = 0; i < 6; i++) root.Activities.Add(new WriteMessage { Message = "ordinary" });
        var log = Invoke(root, new()
        {
            [SuperExtensionsSettingKeys.FailureThreshold] = 2,
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100}"""
        }, broken, healthy);

        Assert.Equal(2, log.Messages.Count(line => line.EndsWith("[SUPER-D005]")));
        Assert.Single(log.Messages, line => line.EndsWith("[SUPER-D006]"));
        var summary = Summary(log);
        Assert.Contains($"disabled={typeof(ThrowingExtension).FullName}", summary);
        Assert.Contains("extensionErrors=3 dispatcherErrors=0", summary);
        Assert.Contains("Healthy(accepted=6 exported=6 dropped=0 failed=0 pending=0)", summary);
        var status = Assert.IsType<SuperStatus>(healthy.Completed);
        Assert.Equal(3, status.ExtensionErrors);
        Assert.Equal(typeof(ThrowingExtension).FullName, Assert.Single(status.DisabledExtensions));
        Assert.Equal(6, status.Volume.Selected);
        Assert.Equal(6, Assert.Single(status.Sinks).Exported);
        Assert.Null(SuperExtensions.CurrentStatus);
    }

    [Theory]
    [InlineData(false, "SUPER-D008")]
    [InlineData(true, "SUPER-D009")]
    public void NamedDeliveryCountsStayDetachedAndSummaryDistinguishesRejectionsFromExportErrors(
        bool failExport, string expectedCode)
    {
        using var good = new Destination("Good");
        using var other = new Destination("Other", failExport);
        if (!failExport) other.Dispose(); // A closed queue rejects deterministically.
        var snapshots = new List<SuperStatus>();
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), ReadStatus(snapshots), new WriteMessage { Message = "go" } }
        };
        var log = Invoke(root, new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100}""",
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"deliveries"}"""
        }, good, other);

        var startup = Startup(log);
        Assert.Contains(typeof(Destination).FullName!, startup);
        Assert.Contains("sinks=Good,Other", startup);
        var before = Assert.Single(snapshots);
        Assert.Equal(SuperAttachPath.Host, before.Attach?.Path);
        Assert.Equal("deliveries", before.RedactionPolicyId);
        Assert.Contains("Project", before.ConfigurationSources);
        Assert.Contains(typeof(Destination).FullName!, before.Extensions);
        Assert.Equal(new[] { "Good", "Other" }, before.Sinks.Select(s => s.Name));
        Assert.All(before.Sinks, sink => Assert.Equal(new SuperSinkStatus(sink.Name, 0, 0, 0, 0), sink));
        Assert.Equal(0, before.Volume.Selected);

        var after = Assert.IsType<SuperStatus>(good.Completed);
        Assert.Equal(1, after.Volume.Selected);
        Assert.Equal(new SuperSinkStatus("Good", 1, 1, 0, 0), after.Sinks[0]);
        Assert.Equal(failExport ? new SuperSinkStatus("Other", 1, 0, 0, 1) :
            new SuperSinkStatus("Other", 0, 0, 1, 0), after.Sinks[1]);
        Assert.All(after.Sinks, sink => Assert.Equal(0, sink.Pending));
        var summary = Summary(log);
        Assert.EndsWith($"[{expectedCode}]", summary);
        Assert.Contains("Good(accepted=1 exported=1 dropped=0 failed=0 pending=0)", summary);
        Assert.Contains(failExport ? "Other(accepted=1 exported=0 dropped=0 failed=1 pending=0)" :
            "Other(accepted=0 exported=0 dropped=1 failed=0 pending=0)", summary);
        Assert.DoesNotContain(log.Messages, line => line.Contains(Secret));
    }

    [Fact]
    public void PersistentExportFailuresProduceOneSummaryWarningAcrossManyBatches()
    {
        using var offline = new Destination("Offline", fail: true);
        using var healthy = new Destination("Healthy");
        var root = new Sequence { Activities = { new SuperInitialize() } };
        for (int i = 0; i < 32; i++) root.Activities.Add(new WriteMessage { Message = "ordinary" });
        var log = Invoke(root, new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100}"""
        }, offline, healthy);

        var warning = Assert.Single(log.Entries, entry => entry.Level == TraceEventType.Warning);
        Assert.Equal(Summary(log), warning.Message);
        Assert.EndsWith("[SUPER-D009]", warning.Message);
        Assert.Contains("Offline(accepted=32 exported=0 dropped=0 failed=32 pending=0)", warning.Message);
        Assert.Contains("Healthy(accepted=32 exported=32 dropped=0 failed=0 pending=0)", warning.Message);
        Assert.DoesNotContain(log.Messages, line => line.Contains(Secret));
        var status = Assert.IsType<SuperStatus>(offline.Completed);
        Assert.Equal(32, Assert.Single(status.Sinks, sink => sink.Name == "Offline").Failed);
        Assert.Equal(0, status.ExtensionErrors);
    }

    [Fact]
    public async Task ConcurrentBindingsKeepSeparateCountersAndWarningLimitsAcrossRebinds()
    {
        using var debug = new EnvironmentSetting("SUPER_DIAGNOSTICS", "1");
        static RecordingExecutorRuntime Run(string name)
        {
            var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
            using var state = new RunConfigurationState();
            for (int binding = 0; binding < 2; binding++)
            {
                var resolver = state.Current = new RunConfiguration(runtime: runtime, state: state);
                using var scope = new RuntimeScope(runtime, resolver);
                for (int i = 0; i < 5; i++) RunHealth.Warn("SUPER-D014", name);
                RunHealth.Warn("SUPER-D012", name);
                resolver.Health.Unmapped();
                var status = Assert.IsType<SuperStatus>(SuperExtensions.CurrentStatus);
                Assert.Equal(binding + 1, status.UnmappedActivities);
            }
            Assert.Null(SuperExtensions.CurrentStatus);
            return (RecordingExecutorRuntime)runtime;
        }

        var logs = await Task.WhenAll(Task.Run(() => Run("first")), Task.Run(() => Run("second")));
        for (int i = 0; i < logs.Length; i++)
        {
            var messages = logs[i].Messages;
            Assert.Single(messages, line => line.EndsWith("[SUPER-D010]"));
            Assert.All(messages.Where(line => !line.EndsWith("[SUPER-D010]")),
                line => Assert.Contains(i == 0 ? "first" : "second", line));
            Assert.Equal(3, messages.Count(line => line.EndsWith("[SUPER-D014]")));
            Assert.Equal(2, messages.Count(line => line.EndsWith("[SUPER-D012]")));
        }
    }

    private static RecordingExecutorRuntime Invoke(Sequence root, Dictionary<string, object>? project = null,
        params IActivityExtension[] extensions)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var host = (RecordingExecutorRuntime)runtime;
        if (project != null) host.Settings = new DictionarySettingsReader(project);
        var invoker = new WorkflowInvoker(root);
        if (extensions.Length > 0) invoker.UseSuperExtensions(root, extensions);
        invoker.Extensions.Add(runtime);
        invoker.Invoke(TimeSpan.FromSeconds(30));
        return host;
    }

    private static string Startup(RecordingExecutorRuntime log) =>
        Assert.Single(log.Messages, line => line.Contains("binding=initial status="));

    private static string Summary(RecordingExecutorRuntime log) =>
        Assert.Single(log.Messages, line => line.Contains("Super run summary"));

    private sealed class FailedLookup : CodeActivity
    {
        internal const string Key = "Super.Example.Late";

        protected override void Execute(CodeActivityContext context)
        {
            var settings = SuperExtensions.SettingsForRun(context);
            for (int i = 0; i < 5; i++)
                Assert.Throws<ConfigurationFailure>(() => settings.TryGetValue(Key, out string _));
        }
    }

    private static Sequence ReadStatus(List<SuperStatus> snapshots)
    {
        var status = new Variable<SuperStatus>("status");
        return new Sequence
        {
            Variables = { status },
            Activities =
            {
                new GetSuperStatus { Status = new OutArgument<SuperStatus>(status) },
                new AddToCollection<SuperStatus>
                {
                    Collection = new InArgument<ICollection<SuperStatus>>(_ => snapshots),
                    Item = new InArgument<SuperStatus>(status)
                }
            }
        };
    }

    private sealed class EnvironmentSetting : IDisposable
    {
        private readonly string _name;
        private readonly string? _previous;

        internal EnvironmentSetting(string name, string? value)
        {
            _name = name;
            _previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
    }

    private sealed class Destination(string name, bool fail = false) :
        IWorkflowEventExtension, ISinkExtension, IDisposable
    {
        private readonly SinkPipeline _pipeline = new(new Exporter(fail),
            new SinkOptions { DiagnosticName = name, BatchSize = 1, MaxRetries = 0, DrainTimeout = TimeSpan.FromSeconds(10) });

        public string Name => name;
        public string SinkName => name;
        public WorkflowEvents Subscriptions => WorkflowEvents.Lifecycle;
        public SuperStatus? Completed { get; private set; }
        public bool AppliesTo(Activity activity) => activity is WriteMessage;
        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            _pipeline.TryEnqueue(new SinkEvent("write"));
            context.FlushOnCompletion(() => _pipeline.Flush());
        }
        public void OnRunCompleted(RunCompletedEvent context) => Completed = SuperExtensions.CurrentStatus;
        public void Dispose() => _pipeline.Dispose();
    }

    private sealed class Exporter(bool fail) : ISink
    {
        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken) =>
            fail ? ValueTask.FromException(new InvalidOperationException(Secret)) : ValueTask.CompletedTask;
    }
}
