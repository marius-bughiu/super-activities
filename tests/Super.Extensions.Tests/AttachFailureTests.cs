using System.Activities;
using System.Activities.Hosting;
using System.Activities.Statements;
using System.Reflection;
using System.Runtime.InteropServices;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions.Tests;

/// <summary>
/// The compatibility hook uses CoreWF internals that a Robot update can change. A failed attach
/// must not fault the job unless the project asks for it, and must say exactly what failed.
/// </summary>
public sealed class AttachFailureTests : IDisposable
{
    private const string AttachWarning = "could not attach to this workflow";
    private readonly RecordingExtension _recording = new();
    private readonly IExecutorRuntime _host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();

    public AttachFailureTests()
    {
        SuperExtensions.Clear();
        SuperExtensions.Register(_recording);
        AttachStatusStore.Last = null;
        Mark.Marks.Clear();
        ProbeTrackingProvider.Installed.Clear();
        ProbeTrackingProvider.TrackingOn.Clear();
        RecordInstanceId.Ids.Clear();
    }

    public void Dispose()
    {
        LiveExecutionHook.Resolver = ReflectionHookMemberResolver.Instance;
        SuperExtensions.Clear();
        AttachStatusStore.Last = null;
    }

    private RecordingExecutorRuntime Host => (RecordingExecutorRuntime)(object)_host;

    private List<string> Log => Host.Messages;

    private List<string> Warnings => Host.Entries
        .Where(e => e.Level == TraceEventType.Warning)
        .Select(e => e.Message)
        .ToList();

    private static Sequence Workflow(Activity first) => new()
    {
        Activities = { first, new WriteMessage { DisplayName = "Greet", Message = new InArgument<string>("hi") } },
    };

    /// <summary>Super Initialize, a probe of the host's tracking provider, a greeting and a marker.</summary>
    private static Sequence ProbedWorkflow() => new()
    {
        Activities =
        {
            new FallbackInitialize(),
            new ProbeTrackingProvider(),
            new WriteMessage { DisplayName = "Greet", Message = new InArgument<string>("hi") },
            new Mark { Label = "after" },
        },
    };

    private void Run(Activity root)
    {
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_host); // the Robot provides IExecutorRuntime as a workflow extension
        invoker.Invoke(TimeSpan.FromSeconds(30));
    }

    private static DictionarySettingsReader Settings(string key, object value) => new(new Dictionary<string, object> { [key] = value });

    // WorkflowInvoker can run activities on a worker. Open the competing scope inside Execute
    // so attachment enters and returns to it on the workflow thread.
    private sealed class AttachInScope(DictionarySettingsReader? settings, IExecutorRuntime? runtime = null) : CodeActivity
    {
        public bool? FailJob { get; private set; }

        protected override void Execute(CodeActivityContext context)
        {
            using var outer = new RuntimeScope(runtime, settings);
            Assert.Same(settings, SuperExtensions.CurrentSettings);
            Assert.Same(runtime, RuntimeScope.Host);
            FailJob = SuperAttacher.Attach(context, default).FailJob;
            Assert.Same(settings, SuperExtensions.CurrentSettings);
            Assert.Same(runtime, RuntimeScope.Host);
        }
    }

    [Theory]
    [InlineData("_executor", "ActivityContext._executor", "reach the workflow executor")]
    [InlineData("_host", "ActivityExecutor._host", "reach the workflow executor")]
    [InlineData("WorkflowDefinition", "WorkflowInstance.WorkflowDefinition", "resolve the root activity")]
    [InlineData("_trackingProvider", "WorkflowInstance._trackingProvider", "find the tracking provider")]
    [InlineData("AddParticipant", "TrackingProvider.AddParticipant", "add the tracking participant")]
    [InlineData("HasTrackingParticipant", "WorkflowInstance.HasTrackingParticipant", "turn on tracking")]
    public void MissingRuntimeMember_WorkflowCompletes_WithOneWarningNamingIt(string missing, string member, string step)
    {
        LiveExecutionHook.Resolver = new FaultyResolver(missing);

        Run(Workflow(new FallbackInitialize()));

        var warning = Assert.Single(Warnings);
        Assert.Contains(AttachWarning + ", so it runs without extensions", warning);
        Assert.Contains($"Could not {step}: ", warning);
        Assert.Contains(member, warning);
        Assert.Contains(RuntimeInformation.FrameworkDescription, warning);
        Assert.EndsWith("[SUPER-D003]", warning);
        Assert.Contains("binding=initial status=Failed", warning);
        Assert.Empty(_recording.Events);
        var status = AttachStatusStore.Last!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Equal(step, status.Step);
        Assert.Equal(member, status.Member);
    }

    [Fact]
    public void IncompatibleAddParticipantIsRejectedBeforeChangingHostTracking()
    {
        LiveExecutionHook.Resolver = new FaultyResolver(addParticipant: typeof(string).GetMethod(nameof(string.ToUpperInvariant)));
        Run(ProbedWorkflow());
        var status = AttachStatusStore.Last!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Equal("TrackingProvider.AddParticipant", status.Member);
        Assert.Contains("must accept a single tracking participant", status.Reason);
        Assert.Equal(new[] { false }, ProbeTrackingProvider.Installed);
        Assert.Equal(new[] { "after" }, Mark.Marks);
    }

    [Fact]
    public void ThrowingAddParticipant_IsContained()
    {
        LiveExecutionHook.Resolver = new FaultyResolver(addParticipant: typeof(RejectingTrackingProvider).GetMethod(nameof(RejectingTrackingProvider.AddParticipant)));

        Run(Workflow(new FallbackInitialize()));

        var status = AttachStatusStore.Last!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Equal("TrackingProvider.AddParticipant", status.Member);
        Assert.Contains("rejected the participant", status.Reason);
        Assert.Contains(AttachWarning, Assert.Single(Warnings));
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void FailedAttach_WithHostTracking_LeavesTheHostParticipantWorking()
    {
        // When the host already tracks (as the Robot does), a failed attach must not disturb its provider.
        LiveExecutionHook.Resolver = new FaultyResolver("AddParticipant");
        var hostParticipant = new CountingTrackingParticipant();
        var invoker = new WorkflowInvoker(Workflow(new FallbackInitialize()));
        invoker.Extensions.Add(_host);
        invoker.Extensions.Add(hostParticipant);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
        Assert.True(hostParticipant.Records > 0);
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void MissingTrackingFlag_LeavesTheHostUntouched()
    {
        // CoreWF tracks nothing while HasTrackingParticipant is false, so a provider installed without it
        // would only look attached.
        LiveExecutionHook.Resolver = new FaultyResolver("HasTrackingParticipant");

        Run(ProbedWorkflow());

        Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
        Assert.Equal(new[] { false }, ProbeTrackingProvider.Installed);
        Assert.Equal(new[] { "after" }, Mark.Marks);
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void ThrowingTrackingFlag_RollsBackTheProvider_AndTheWorkflowCompletes()
    {
        LiveExecutionHook.Resolver = new FaultyResolver(trackingFlag: typeof(RejectingTrackingFlag).GetProperty(nameof(RejectingTrackingFlag.HasTrackingParticipant)));

        Run(ProbedWorkflow());

        var status = AttachStatusStore.Last!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Equal("turn on tracking", status.Step);
        Assert.Equal("WorkflowInstance.HasTrackingParticipant", status.Member);
        Assert.Contains("cannot be set", status.Reason);
        Assert.Single(Warnings);
        Assert.Equal(new[] { false }, ProbeTrackingProvider.Installed); // the host is left as it was
        Assert.Equal(new[] { "after" }, Mark.Marks);
        Assert.Empty(_recording.Events);
    }

    private static PropertyInfo RealTrackingFlag
        => ReflectionHookMemberResolver.Instance.FindProperty(typeof(WorkflowInstance), "HasTrackingParticipant")!;

    // In the next four tests the attach fails after tracking was turned on: reading the flag back throws.
    // CoreWF reads the provider whenever tracking is on and a missing one aborts the run, so the provider
    // may only go once tracking reads as off; otherwise it stays, with the dispatcher in it stopped.

    [Fact]
    public void FailureAfterTrackingWasTurnedOn_TurnsItOff_ThenRemovesTheProvider()
    {
        LiveExecutionHook.Resolver = new FaultyResolver(trackingFlag: new FaultyTrackingFlag(RealTrackingFlag, FaultyTrackingFlag.Reset.Works, readableAfterFirstRead: true));

        Run(ProbedWorkflow());

        var status = AttachStatusStore.Last!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Contains("cannot be read", status.Reason);
        Assert.Equal(new[] { false }, ProbeTrackingProvider.Installed);
        Assert.Equal(new[] { false }, ProbeTrackingProvider.TrackingOn);
        Assert.Equal(new[] { "after" }, Mark.Marks);
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void ResetThatThrows_KeepsTheProvider_AndDeliversNothing()
    {
        LiveExecutionHook.Resolver = new FaultyResolver(trackingFlag: new FaultyTrackingFlag(RealTrackingFlag, FaultyTrackingFlag.Reset.Throws, readableAfterFirstRead: true));

        Run(ProbedWorkflow());

        Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
        Assert.Equal(new[] { true }, ProbeTrackingProvider.Installed);
        Assert.Equal(new[] { true }, ProbeTrackingProvider.TrackingOn);
        Assert.Equal(new[] { "after" }, Mark.Marks);
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void ResetThatHasNoEffect_KeepsTheProvider_AndDeliversNothing()
    {
        LiveExecutionHook.Resolver = new FaultyResolver(trackingFlag: new FaultyTrackingFlag(RealTrackingFlag, FaultyTrackingFlag.Reset.HasNoEffect, readableAfterFirstRead: true));

        Run(ProbedWorkflow());

        Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
        Assert.Equal(new[] { true }, ProbeTrackingProvider.Installed);
        Assert.Equal(new[] { true }, ProbeTrackingProvider.TrackingOn);
        Assert.Equal(new[] { "after" }, Mark.Marks);
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void UnreadableFlag_KeepsTheProvider_AndDeliversNothing()
    {
        // The reset works, but tracking can't be confirmed off, so the provider stays.
        LiveExecutionHook.Resolver = new FaultyResolver(trackingFlag: new FaultyTrackingFlag(RealTrackingFlag, FaultyTrackingFlag.Reset.Works, readableAfterFirstRead: false));

        Run(ProbedWorkflow());

        Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
        Assert.Equal(new[] { true }, ProbeTrackingProvider.Installed);
        Assert.Equal(new[] { false }, ProbeTrackingProvider.TrackingOn);
        Assert.Equal(new[] { "after" }, Mark.Marks);
        Assert.Empty(_recording.Events);
    }

    /// <summary>Super Initialize twice in one run (a retry), then the probe, a greeting and a marker.</summary>
    private static Sequence RetriedWorkflow() => new()
    {
        Activities =
        {
            new FallbackInitialize(),
            new FallbackInitialize(),
            new ProbeTrackingProvider(),
            new WriteMessage { DisplayName = "Greet", Message = new InArgument<string>("hi") },
            new Mark { Label = "after" },
        },
    };

    [Fact]
    public void RetryInTheSameRun_AfterAProviderWasKeptUnconfirmed_StaysFailed()
    {
        // The first attach keeps the provider because tracking can't be confirmed off; the retry must not
        // join a provider whose tracking it can't confirm on.
        LiveExecutionHook.Resolver = new FaultyResolver(trackingFlag: new FaultyTrackingFlag(RealTrackingFlag, FaultyTrackingFlag.Reset.Works, readableAfterFirstRead: false));

        Run(RetriedWorkflow());

        var status = AttachStatusStore.Last!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Contains("can't be confirmed", status.Reason);
        Assert.Equal(2, Warnings.Count); // one per failed attach
        Assert.Single(Log, line => line.Contains("binding=initial status=Failed"));
        Assert.All(Warnings, line => Assert.EndsWith("[SUPER-D003]", line));
        Assert.Equal(new[] { true }, ProbeTrackingProvider.Installed);
        Assert.Equal(new[] { false }, ProbeTrackingProvider.TrackingOn);
        Assert.Equal(new[] { "after" }, Mark.Marks);
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void RetryInTheSameRun_AfterAProviderWithTrackingOffWasLeftBehind_StaysFailed()
    {
        // The first attach turns tracking off but can't remove the provider; the retry sees tracking off.
        LiveExecutionHook.Resolver = new FaultyResolver(
            trackingFlag: new FaultyTrackingFlag(RealTrackingFlag, FaultyTrackingFlag.Reset.Works, readableAfterFirstRead: true),
            providerCannotBeRemoved: true);

        Run(RetriedWorkflow());

        var status = AttachStatusStore.Last!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Contains("Tracking is off", status.Reason);
        Assert.Equal(2, Warnings.Count);
        Assert.Equal(new[] { true }, ProbeTrackingProvider.Installed);
        Assert.Equal(new[] { false }, ProbeTrackingProvider.TrackingOn);
        Assert.Equal(new[] { "after" }, Mark.Marks);
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void SetterOnlyTrackingFlag_FailsBeforeTouchingTheHost()
    {
        // Without a getter, tracking can't be confirmed on after setting it.
        LiveExecutionHook.Resolver = new FaultyResolver(trackingFlag: new FaultyTrackingFlag(RealTrackingFlag, FaultyTrackingFlag.Reset.Works, readableAfterFirstRead: true, hasGetter: false));

        Run(ProbedWorkflow());

        var status = AttachStatusStore.Last!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Equal("WorkflowInstance.HasTrackingParticipant", status.Member);
        Assert.Contains("has no getter", status.Reason);
        Assert.Equal(new[] { false }, ProbeTrackingProvider.Installed);
        Assert.Equal(new[] { false }, ProbeTrackingProvider.TrackingOn);
        Assert.Equal(new[] { "after" }, Mark.Marks);
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void TrackingFlagThatDoesNotTakeEffect_RollsBackTheProvider()
    {
        LiveExecutionHook.Resolver = new FaultyResolver(trackingFlag: typeof(IgnoredTrackingFlag).GetProperty(nameof(IgnoredTrackingFlag.HasTrackingParticipant)));

        Run(ProbedWorkflow());

        var status = AttachStatusStore.Last!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Equal("WorkflowInstance.HasTrackingParticipant", status.Member);
        Assert.Contains("stayed false", status.Reason);
        Assert.Equal(new[] { false }, ProbeTrackingProvider.Installed);
        Assert.Equal(new[] { "after" }, Mark.Marks);
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void RegisteredExtensionWhoseNameThrows_DoesNotBlockDiscovery()
    {
        SuperExtensions.Clear();
        var flaky = new ThrowingExtension("Flaky", FailAt.None);
        SuperExtensions.Register(flaky);
        flaky.ThrowOnName = true; // its name worked when it registered, but not any more
        using var scope = new RuntimeScope(_host);
        var discovered = ExtensionDiscovery.Discover([typeof(RecordingExtension).Assembly]);
        var recording = Assert.Single(discovered.OfType<RecordingExtension>());
        Assert.Contains(Warnings, line => line.Contains("Name is missing or unreadable"));
        var root = Workflow(new SuperInitialize());
        new WorkflowInvoker(root).UseSuperExtensions(root, discovered).Invoke();

        Assert.Contains(recording.Events, e => e.Name == "Greet" && e.State == "Closed");
        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);
    }

    [Fact]
    public void AttachStatus_IsKeptPerRun()
    {
        LiveExecutionHook.Resolver = new FaultyResolver("_trackingProvider");
        Run(new Sequence { Activities = { new RecordInstanceId(), new FallbackInitialize() } });
        LiveExecutionHook.Resolver = ReflectionHookMemberResolver.Instance;
        Run(new Sequence { Activities = { new RecordInstanceId(), new SuperInitialize() } });

        Assert.Equal(2, RecordInstanceId.Ids.Count);
        Assert.Equal(SuperAttachState.Failed, SuperExtensions.GetAttachStatus(RecordInstanceId.Ids[0])!.State);
        Assert.Equal(SuperAttachState.Attached, SuperExtensions.GetAttachStatus(RecordInstanceId.Ids[1])!.State);
        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State); // the last one in the process
        Assert.Null(SuperExtensions.GetAttachStatus(Guid.NewGuid()));
    }

    [Theory]
    [InlineData("_trackingProvider", "WorkflowInstance._trackingProvider")]
    [InlineData("HasTrackingParticipant", "WorkflowInstance.HasTrackingParticipant")]
    public void FailTheJob_FaultsWithAnExceptionNamingTheMember(string missing, string member)
    {
        Host.Settings = Settings(SuperExtensionsSettingKeys.FailJobOnAttachFailure, true);
        LiveExecutionHook.Resolver = new FaultyResolver(missing);

        var thrown = Assert.ThrowsAny<Exception>(() => Run(Workflow(new FallbackInitialize())));

        var attach = Assert.IsType<SuperAttachException>(thrown);
        Assert.Equal(member, attach.Member);
        Assert.Contains(member, attach.Message);
        var warning = Assert.Single(Warnings);
        Assert.Contains("Super Initialize throws", warning);
        Assert.DoesNotContain("runs without extensions", warning);
        Assert.DoesNotContain("To stop the job instead", warning);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, true)]
    public void FailTheJob_UsesTheCurrentRobotEvenInsideACompetingScope(bool? configured, bool competing)
    {
        const string key = SuperExtensionsSettingKeys.FailJobOnAttachFailure;
        Host.Settings = configured.HasValue ? Settings(key, configured.Value) : null;
        var attach = new AttachInScope(Settings(key, competing));
        LiveExecutionHook.Resolver = new FaultyResolver("_trackingProvider");

        Run(Workflow(attach));

        Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
        Assert.Equal(configured == true, attach.FailJob);
        Assert.Contains(configured == true ? "Super Initialize throws" : "runs without extensions", Assert.Single(Warnings));
    }

    [Fact]
    public void RunWithoutSettings_DoesNotInheritAnEarlierRunsPolicy()
    {
        Host.Settings = Settings(SuperExtensionsSettingKeys.FailJobOnAttachFailure, true);
        Run(Workflow(new SuperInitialize()));
        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);

        // The next run has no settings and must continue despite the first run's policy.
        Host.Settings = null;
        LiveExecutionHook.Resolver = new FaultyResolver("_trackingProvider");
        Run(Workflow(new FallbackInitialize()));

        Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
        Assert.Contains("runs without extensions", Assert.Single(Warnings));
    }

    [Fact]
    public void RunWithoutSettings_UsesTheDefaultThresholdInsideACompetingScope()
    {
        Host.Settings = null;
        var attach = new AttachInScope(Settings(SuperExtensionsSettingKeys.FailureThreshold, 2));
        SuperExtensions.Register(new ThrowingExtension("Breaks", FailAt.OnActivityStarted));
        var greeting = () => new WriteMessage { Message = new InArgument<string>("hi") };

        Run(new Sequence { Activities = { attach, greeting(), greeting(), greeting() } });

        Assert.Equal(3, Log.Count(m => m.Contains("extension 'Breaks' threw")));
        Assert.DoesNotContain(Log, m => m.Contains("'Breaks' failed in OnActivityStarted") && m.Contains("is disabled"));
    }

    [Fact]
    public void FailureThreshold_IsReadFromTheRunsSettings()
    {
        Host.Settings = Settings(SuperExtensionsSettingKeys.FailureThreshold, 2);
        var attach = new AttachInScope(Settings(SuperExtensionsSettingKeys.FailureThreshold, 100));
        SuperExtensions.Register(new ThrowingExtension("Breaks", FailAt.OnActivityStarted));
        var greeting = () => new WriteMessage { Message = new InArgument<string>("hi") };

        Run(new Sequence { Activities = { attach, greeting(), greeting(), greeting() } });

        Assert.Contains(Log, m => m.Contains("'Breaks' failed in OnActivityStarted 2 times in a row and is disabled"));
    }

    [Fact]
    public void FailTheJob_ExceptionCanBeCaughtByTryCatchAroundSuperInitialize()
    {
        Host.Settings = Settings(SuperExtensionsSettingKeys.FailJobOnAttachFailure, true);
        LiveExecutionHook.Resolver = new FaultyResolver("_trackingProvider");
        var guarded = new TryCatch
        {
            Try = new FallbackInitialize(),
            Catches =
            {
                new Catch<SuperAttachException>
                {
                    Action = new ActivityAction<SuperAttachException> { Handler = new Mark { Label = "caught" } },
                },
            },
        };

        Run(Workflow(guarded));

        Assert.Equal(new[] { "caught" }, Mark.Marks);
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void MissingProviderFallsBackAndReportsThePath()
    {
        Run(Workflow(new FallbackInitialize()));
        Assert.Equal(SuperAttachPath.Reflection, AttachStatusStore.Last!.Path);
        Assert.Single(Log, line => line.Contains("path=Reflection"));
        var startup = Assert.Single(Log, line => line.Contains("binding=initial status=Attached"));
        Assert.Contains("path=Reflection", startup);
        Assert.EndsWith("[SUPER-D002]", startup);
        Assert.Single(_recording.Events, e => e.Name == "Greet" && e.State == "Closed");
    }

    [Fact]
    public void SuccessfulAttach_LogsNoWarning()
    {
        Run(Workflow(new SuperInitialize()));

        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);
        Assert.Empty(Warnings);
        Assert.Contains(_recording.Events, e => e.Name == "Greet" && e.State == "Closed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SuccessfulAttach_LogsTheRuntimeOncePerWorkflow(bool registeredByHost)
    {
        var root = new Sequence { Activities = { new SuperInitialize(), new SuperInitialize() } };
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_host);
        if (registeredByHost) invoker.UseSuperExtensions(root);

        var fingerprint = SuperAttacher.RuntimeFingerprint();
        for (int run = 0; run < 2; run++)
        {
            Host.Entries.Clear();
            invoker.Invoke(TimeSpan.FromSeconds(30));

            var entry = Assert.Single(Host.Entries, e => e.Message.Contains(fingerprint));
            Assert.Equal(TraceEventType.Information, entry.Level);
            Assert.EndsWith("[SUPER-D001]", entry.Message);
            Assert.Contains($"path={(registeredByHost ? "Host" : "Provider")} binding=initial status=Attached", entry.Message);
            Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);
        }
    }

    [Fact]
    public void SuccessfulAttach_AFailingRuntimeLogCannotFailTheJob()
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, ThrowingLogger>();
        var logger = (ThrowingLogger)runtime;
        logger.Settings = Settings(SuperExtensionsSettingKeys.FailJobOnAttachFailure, true);
        var invoker = new WorkflowInvoker(Workflow(new SuperInitialize()));
        invoker.Extensions.Add(runtime);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Contains(logger.Messages, m => m.Contains(SuperAttacher.RuntimeFingerprint()));
        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);
        Assert.Contains(_recording.Events, e => e.Name == "Greet" && e.State == "Closed");
    }

    public class ThrowingLogger : RecordingExecutorRuntime
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = base.Invoke(targetMethod, args);
            if (targetMethod?.Name == nameof(IExecutorRuntime.LogMessage))
                throw new InvalidOperationException("Robot log unavailable");
            return result;
        }
    }

    [Fact]
    public void SuccessfulAttach_WithHostTracking_BothReceiveEvents()
    {
        // The Robot always tracks, so this is the path a job takes: Super joins the host's provider.
        var hostParticipant = new CountingTrackingParticipant();
        var invoker = new WorkflowInvoker(Workflow(new SuperInitialize()));
        invoker.Extensions.Add(_host);
        invoker.Extensions.Add(hostParticipant);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);
        Assert.True(hostParticipant.Records > 0);
        Assert.Contains(_recording.Events, e => e.Name == "Greet" && e.State == "Closed");
        Assert.Empty(Warnings);
    }

    [Fact]
    public void ThrowingCapturesArguments_DoesNotStopTheAttach()
    {
        SuperExtensions.Register(new ThrowingExtension("NoCapture", FailAt.None) { ThrowOnCapturesArguments = true });

        Run(Workflow(new SuperInitialize()));

        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);
        Assert.Single(Log, m => m.Contains("in CapturesArguments"));
        Assert.Contains(_recording.Events, e => e.Name == "Greet" && e.State == "Closed");
    }

    [Fact]
    public void AttachWarning_GoesToThisRunsRuntime_EvenIfAnotherWorkflowBindsMeanwhile()
    {
        var other = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        LiveExecutionHook.Resolver = new FaultyResolver("_trackingProvider", beforeLookup: () =>
        {
            using var nested = new RuntimeScope(other);
            RuntimeScope.Log("Nested workflow");
        });

        Run(Workflow(new AttachInScope(null, other)));

        Assert.Contains(AttachWarning, Assert.Single(Warnings));
        var otherLog = ((RecordingExecutorRuntime)other).Messages;
        Assert.Contains(otherLog, m => m.Contains("Nested workflow"));
        Assert.DoesNotContain(otherLog, m => m.Contains(AttachWarning));
    }

    [Fact]
    public void ExceptionWithUnreadableMessage_StillNamesTheMember()
    {
        LiveExecutionHook.Resolver = new FaultyResolver(addParticipant: typeof(HostileTrackingProvider).GetMethod(nameof(HostileTrackingProvider.AddParticipant)));

        Run(Workflow(new FallbackInitialize()));

        var status = AttachStatusStore.Last!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Equal("TrackingProvider.AddParticipant", status.Member);
        Assert.Contains("(message unavailable)", status.Reason);
    }

    [Fact]
    public void ExceptionGuard_SeesFatalExceptionsThroughReflectionWrappers()
    {
        var oom = new OutOfMemoryException("test: out of memory");
        var wrapped = new TargetInvocationException(new TargetInvocationException(oom));

        Assert.True(ExceptionGuard.IsFatal(wrapped));
        Assert.False(ExceptionGuard.IsFatal(new TargetInvocationException(new InvalidOperationException())));
        Assert.Same(oom, ExceptionGuard.Unwrap(wrapped));
        Assert.Same(oom, Assert.Throws<OutOfMemoryException>(() => ExceptionGuard.ThrowIfFatal(wrapped)));
        var typeInit = new TypeInitializationException("Poisoned", new TargetInvocationException(oom));
        Assert.True(ExceptionGuard.IsFatal(typeInit));
        Assert.Same(oom, ExceptionGuard.Unwrap(typeInit));
        Assert.Same(oom, Assert.Throws<OutOfMemoryException>(() => ExceptionGuard.ThrowIfFatal(typeInit)));
        Assert.False(ExceptionGuard.IsFatal(new TypeInitializationException("Broken", new InvalidOperationException())));
        ExceptionGuard.ThrowIfFatal(new TargetInvocationException(new InvalidOperationException())); // returns
    }

    [Fact]
    public void RollbackSteps_ContainOrdinaryFailures_ButNotFatalOnes()
    {
        var fatalGetter = typeof(ReflectionTargets).GetMethod(nameof(ReflectionTargets.ThrowOutOfMemory))!;
        var failingGetter = typeof(ReflectionTargets).GetMethod(nameof(ReflectionTargets.ThrowInvalidOperation))!;

        Assert.False(LiveExecutionHook.TryRun(() => failingGetter.Invoke(null, null)));
        Assert.Throws<OutOfMemoryException>(() => LiveExecutionHook.TryRun(() => fatalGetter.Invoke(null, null)));
        Assert.False(LiveExecutionHook.TrackingIsOff(new object(), failingGetter));
        Assert.Throws<OutOfMemoryException>(() => LiveExecutionHook.TrackingIsOff(new object(), fatalGetter));
    }

    [Fact]
    public void Discovery_SkipsAThrowingConstructor_ButRethrowsAFatalOne()
    {
        using var scope = new RuntimeScope(_host);
        ExtensionDiscovery.Discover([typeof(ThrowingConstructorExtension).Assembly]);
        Assert.Contains(Log, m => m.Contains("failed to create extension") && m.Contains("InvalidOperationException: constructor failure"));

        Assert.Throws<OutOfMemoryException>(() => ExtensionDiscovery.TryCreate(typeof(PoisonedStaticConstructor)));

        ThrowingConstructorExtension.NextException = () => new OutOfMemoryException("test: out of memory");
        try
        {
            Assert.Throws<OutOfMemoryException>(() => ExtensionDiscovery.Discover([typeof(ThrowingConstructorExtension).Assembly]));
        }
        finally
        {
            ThrowingConstructorExtension.NextException = null;
        }
    }

    [Fact]
    public void RuntimeFingerprint_NamesWorkflowBuildDotNetOsAndSuper()
    {
        var fingerprint = SuperAttacher.RuntimeFingerprint();

        var workflowBuild = typeof(Activity).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.Contains($"System.Activities {typeof(Activity).Assembly.GetName().Version}", fingerprint);
        Assert.Contains(workflowBuild, fingerprint); // identifies the UiPath.Workflow build after a Robot update
        Assert.Contains(RuntimeInformation.FrameworkDescription, fingerprint);
        Assert.Contains(RuntimeInformation.OSDescription, fingerprint);
        Assert.Contains("Super.Extensions", fingerprint);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData("true", true)]
    [InlineData("nonsense", false)]
    public void FailJobSetting_IsReadFromProjectSettings(object? configured, bool expected)
    {
        var values = new Dictionary<string, object>();
        if (configured is not null)
        {
            values[SuperExtensionsSettingKeys.FailJobOnAttachFailure] = configured;
        }

        Assert.Equal(expected, SuperExtensionsSettings.ReadFailJobOnAttachFailure(new DictionarySettingsReader(values)));
        Assert.False(SuperExtensionsSettings.ReadFailJobOnAttachFailure(null));
    }
}
