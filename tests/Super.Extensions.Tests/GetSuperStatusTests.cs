using System.Activities;
using System.Activities.Statements;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class GetSuperStatusTests
{
    [Fact]
    public void StandaloneReadReturnsATypedOutputWithoutInitializingTracking()
    {
        var activity = new GetSuperStatus();
        Assert.Equal("Get Super Status", activity.DisplayName);
        var outputs = new WorkflowInvoker(activity).Invoke(TimeSpan.FromSeconds(10));

        var status = Assert.IsType<SuperStatus>(outputs[nameof(GetSuperStatus.Status)]);
        Assert.Null(status.Attach);
        Assert.Empty(status.Extensions);
        Assert.Empty(status.Sinks);
        Assert.Equal(SuperAttacher.RuntimeFingerprint(), status.RuntimeFingerprint);
    }

    [Fact]
    public void EarlierSnapshotsKeepTheirOwnAttachResultAcrossFailureAndRetry()
    {
        var snapshots = new List<SuperStatus>();
        var missing = new Dictionary<string, string> { [SuperExtensionsSettingKeys.FailureThreshold] = "asset:Missing" };
        var root = new Sequence
        {
            Activities =
            {
                ReadInto(snapshots),
                new SuperInitialize { Configuration = new InArgument<Dictionary<string, string>>(_ => missing) },
                ReadInto(snapshots),
                new SuperInitialize(),
                ReadInto(snapshots)
            }
        };
        new WorkflowInvoker(root).Invoke(TimeSpan.FromSeconds(10));

        Assert.Null(snapshots[0].Attach);
        Assert.Equal(SuperAttachState.Failed, snapshots[1].Attach?.State);
        Assert.Equal(SuperAttachState.Attached, snapshots[2].Attach?.State);
        Assert.Equal(SuperAttachPath.Provider, snapshots[2].Attach?.Path);
    }

    [Fact]
    public void HostExtensionIsVisibleAndOutputCaptureExcludesStatus()
    {
        var snapshots = new List<SuperStatus>();
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize(),
                new WriteLine { Text = "ordinary input" },
                ReadInto(snapshots)
            }
        };
        var observer = new CaptureProbe();
        var settings = new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.CaptureOutputArguments] = true,
            [SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"*","arguments":["Status","Text"]}]""",
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"orders"}"""
        });
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], captureArguments: true, projectSettings: settings)
            .Invoke(TimeSpan.FromSeconds(10));

        var status = Assert.Single(snapshots);
        Assert.Equal(SuperAttachState.Attached, status.Attach?.State);
        Assert.Equal(SuperAttachPath.Host, status.Attach?.Path);
        Assert.Equal(typeof(CaptureProbe).FullName, Assert.Single(status.Extensions));
        Assert.Equal("orders", status.RedactionPolicyId);
        Assert.Contains(observer.Closed, e => e.Arguments.TryGetValue("Text", out var value) && value is "ordinary input");
        var read = Assert.Single(observer.Closed, e => e.Activity.TypeName == typeof(GetSuperStatus).FullName);
        Assert.Empty(read.Arguments);
    }

    [Fact]
    public void DisabledWorkflowCanReadItsStatusAndLeaveAnOutputUnbound()
    {
        var snapshots = new List<SuperStatus>();
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), new GetSuperStatus { Status = null }, ReadInto(snapshots) }
        };
        var previous = Environment.GetEnvironmentVariable("SUPER_DISABLED");
        try
        {
            Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
            new WorkflowInvoker(root).Invoke(TimeSpan.FromSeconds(10));
        }
        finally { Environment.SetEnvironmentVariable("SUPER_DISABLED", previous); }

        var status = Assert.Single(snapshots);
        Assert.Equal(SuperAttachState.Disabled, status.Attach?.State);
        Assert.Empty(status.Extensions);
        Assert.Empty(status.Sinks);
    }

    private static Sequence ReadInto(List<SuperStatus> snapshots)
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

    private sealed class CaptureProbe : IActivityExtension
    {
        public string Name => "Status probe";
        public bool CapturesArguments => true;
        public bool AppliesTo(Activity activity) => activity is GetSuperStatus or WriteLine;
        public List<ExtensionExecutionContext> Closed { get; } = new();
        public void OnActivityStarted(ExtensionExecutionContext context) { }
        public void OnActivityClosed(ExtensionExecutionContext context) => Closed.Add(context);
    }
}
