using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using System.Runtime.InteropServices;
using Super.Activities;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

/// <summary>
/// Super Initialize attaches through CoreWF internals that a Robot update can change. A failed attach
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
        SuperRuntime.ProjectSettings = null;
        SuperRuntime.AttachStatus = null;
        Mark.Marks.Clear();
        ProbeTrackingProvider.Installed.Clear();
        RecordInstanceId.Ids.Clear();
    }

    public void Dispose()
    {
        LiveExecutionHook.Resolver = ReflectionHookMemberResolver.Instance;
        SuperExtensions.Clear();
        SuperRuntime.Host = null;
        SuperRuntime.ProjectSettings = null;
        SuperRuntime.AttachStatus = null;
    }

    private List<string> Log => ((RecordingExecutorRuntime)(object)_host).Messages;

    private static Sequence Workflow(Activity first) => new()
    {
        Activities = { first, new WriteMessage { DisplayName = "Greet", Message = new InArgument<string>("hi") } },
    };

    private void Run(Activity root)
    {
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_host); // the Robot provides IExecutorRuntime as a workflow extension
        invoker.Invoke(TimeSpan.FromSeconds(30));
    }

    private static void FailTheJob() => SuperRuntime.ProjectSettings = new DictionarySettingsReader(new Dictionary<string, object>
    {
        [SuperExtensionsSettingKeys.FailJobOnAttachFailure] = true,
    });

    [Theory]
    [InlineData("_executor", "ActivityContext._executor")]
    [InlineData("_host", "ActivityExecutor._host")]
    [InlineData("WorkflowDefinition", "WorkflowInstance.WorkflowDefinition")]
    [InlineData("_trackingProvider", "WorkflowInstance._trackingProvider")]
    [InlineData("AddParticipant", "TrackingProvider.AddParticipant")]
    public void MissingRuntimeMember_WorkflowCompletes_WithOneWarningNamingIt(string missing, string member)
    {
        LiveExecutionHook.Resolver = new FaultyResolver(missing);

        Run(Workflow(new SuperInitialize()));

        var warning = Assert.Single(Log, m => m.Contains(AttachWarning));
        Assert.Contains(member, warning);
        Assert.Contains(RuntimeInformation.FrameworkDescription, warning);
        Assert.Empty(_recording.Events);
        var status = SuperRuntime.AttachStatus!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Equal(member, status.Member);
    }

    [Fact]
    public void ThrowingAddParticipant_IsContained()
    {
        LiveExecutionHook.Resolver = new FaultyResolver(addParticipant: typeof(RejectingTrackingProvider).GetMethod(nameof(RejectingTrackingProvider.AddParticipant)));

        Run(Workflow(new SuperInitialize()));

        var status = SuperRuntime.AttachStatus!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Equal("TrackingProvider.AddParticipant", status.Member);
        Assert.Contains("rejected the participant", status.Reason);
        Assert.Single(Log, m => m.Contains(AttachWarning));
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void FailedAttach_WithHostTracking_LeavesTheHostParticipantWorking()
    {
        // When the host already tracks (as the Robot does), a failed attach must not disturb its provider.
        LiveExecutionHook.Resolver = new FaultyResolver("AddParticipant");
        var hostParticipant = new CountingTrackingParticipant();
        var invoker = new WorkflowInvoker(Workflow(new SuperInitialize()));
        invoker.Extensions.Add(_host);
        invoker.Extensions.Add(hostParticipant);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Equal(SuperAttachState.Failed, SuperRuntime.AttachStatus!.State);
        Assert.True(hostParticipant.Records > 0);
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void MissingTrackingFlag_IsDegraded_AndTheWorkflowCompletes()
    {
        LiveExecutionHook.Resolver = new FaultyResolver("HasTrackingParticipant");
        var root = new Sequence { Activities = { new SuperInitialize(), new ProbeTrackingProvider(), new Mark { Label = "after" } } };

        Run(root);

        var status = SuperRuntime.AttachStatus!;
        Assert.Equal(SuperAttachState.Degraded, status.State);
        Assert.Equal("WorkflowInstance.HasTrackingParticipant", status.Member);
        Assert.Single(Log, m => m.Contains("HasTrackingParticipant"));
        Assert.DoesNotContain(Log, m => m.Contains(AttachWarning));
        Assert.Equal(new[] { true }, ProbeTrackingProvider.Installed); // installed, with the participant in it
        Assert.Equal(new[] { "after" }, Mark.Marks);
    }

    [Fact]
    public void ThrowingTrackingFlag_RollsBackTheProvider_AndTheWorkflowCompletes()
    {
        LiveExecutionHook.Resolver = new FaultyResolver(trackingFlag: typeof(RejectingTrackingFlag).GetProperty(nameof(RejectingTrackingFlag.HasTrackingParticipant)));
        var root = new Sequence { Activities = { new SuperInitialize(), new ProbeTrackingProvider(), new Mark { Label = "after" } } };

        Run(root);

        var status = SuperRuntime.AttachStatus!;
        Assert.Equal(SuperAttachState.Failed, status.State);
        Assert.Equal("WorkflowInstance.HasTrackingParticipant", status.Member);
        Assert.Single(Log, m => m.Contains(AttachWarning));
        Assert.Equal(new[] { false }, ProbeTrackingProvider.Installed); // the host is left as it was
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

        Run(Workflow(new SuperInitialize()));

        // RecordingExtension has a parameterless constructor, so discovery must still register it.
        var discovered = Assert.Single(SuperExtensions.All.OfType<RecordingExtension>());
        Assert.Contains(discovered.Events, e => e.Name == "Greet" && e.State == "Closed");
        Assert.Equal(SuperAttachState.Attached, SuperRuntime.AttachStatus!.State);
    }

    [Fact]
    public void AttachStatus_IsKeptPerRun()
    {
        LiveExecutionHook.Resolver = new FaultyResolver("_trackingProvider");
        Run(new Sequence { Activities = { new RecordInstanceId(), new SuperInitialize() } });
        LiveExecutionHook.Resolver = ReflectionHookMemberResolver.Instance;
        Run(new Sequence { Activities = { new RecordInstanceId(), new SuperInitialize() } });

        Assert.Equal(2, RecordInstanceId.Ids.Count);
        Assert.Equal(SuperAttachState.Failed, SuperRuntime.GetAttachStatus(RecordInstanceId.Ids[0])!.State);
        Assert.Equal(SuperAttachState.Attached, SuperRuntime.GetAttachStatus(RecordInstanceId.Ids[1])!.State);
        Assert.Equal(SuperAttachState.Attached, SuperRuntime.AttachStatus!.State); // the last one in the process
        Assert.Null(SuperRuntime.GetAttachStatus(Guid.NewGuid()));
    }

    [Fact]
    public void FailTheJob_FaultsWithAnExceptionNamingTheMember()
    {
        FailTheJob();
        LiveExecutionHook.Resolver = new FaultyResolver("_trackingProvider");

        var thrown = Assert.ThrowsAny<Exception>(() => Run(Workflow(new SuperInitialize())));

        var attach = Assert.IsType<SuperAttachException>(thrown);
        Assert.Equal("WorkflowInstance._trackingProvider", attach.Member);
        Assert.Contains("_trackingProvider", attach.Message);
    }

    [Fact]
    public void FailTheJob_ExceptionCanBeCaughtByTryCatchAroundSuperInitialize()
    {
        FailTheJob();
        LiveExecutionHook.Resolver = new FaultyResolver("_trackingProvider");
        var guarded = new TryCatch
        {
            Try = new SuperInitialize(),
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
    public void SuccessfulAttach_LogsNoAttachWarning()
    {
        Run(Workflow(new SuperInitialize()));

        Assert.Equal(SuperAttachState.Attached, SuperRuntime.AttachStatus!.State);
        Assert.DoesNotContain(Log, m => m.Contains(AttachWarning));
        Assert.Contains(_recording.Events, e => e.Name == "Greet" && e.State == "Closed");
    }

    [Fact]
    public void ThrowingCapturesArguments_DoesNotStopTheAttach()
    {
        SuperExtensions.Register(new ThrowingExtension("NoCapture", FailAt.None) { ThrowOnCapturesArguments = true });

        Run(Workflow(new SuperInitialize()));

        Assert.Equal(SuperAttachState.Attached, SuperRuntime.AttachStatus!.State);
        Assert.Single(Log, m => m.Contains("in CapturesArguments"));
        Assert.Contains(_recording.Events, e => e.Name == "Greet" && e.State == "Closed");
    }

    [Fact]
    public void RuntimeFingerprint_NamesWorkflowRuntimeDotNetAndSuper()
    {
        var fingerprint = SuperAttacher.RuntimeFingerprint();

        Assert.Contains("System.Activities", fingerprint);
        Assert.Contains(RuntimeInformation.FrameworkDescription, fingerprint);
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
