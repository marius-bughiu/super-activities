using System.Activities;
using System.Activities.Statements;
using TraceEventType = System.Diagnostics.TraceEventType;
using Super.Activities;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;

namespace Super.Extensions.Tests;

/// <summary>
/// An exception escaping the tracking participant aborts the workflow instance, so extension failures
/// must be contained, counted and, past a threshold, stop reaching the extension.
/// </summary>
public sealed class FailureIsolationTests : IDisposable
{
    private readonly RecordingExtension _recording = new();
    private readonly List<string> _warnings = new();

    public FailureIsolationTests()
    {
        SuperExtensions.Clear();
    }

    public void Dispose() => SuperExtensions.Clear();

    private static Sequence Workflow(int messages, bool withSuperInitialize = false)
    {
        var root = new Sequence();
        if (withSuperInitialize)
        {
            root.Activities.Add(new SuperInitialize());
        }
        for (int i = 1; i <= messages; i++)
        {
            root.Activities.Add(new WriteMessage { DisplayName = $"Message {i}", Message = new InArgument<string>("hi") });
        }
        return root;
    }

    private ExtensionDispatchTrackingParticipant Participant(
        Activity root,
        int threshold = ExtensionFailureTracker.DefaultThreshold,
        Func<Activity, IEnumerable<Activity>>? getChildren = null)
    {
        var tracker = new ExtensionFailureTracker(threshold, (message, level) =>
        {
            if (level == TraceEventType.Warning)
            {
                _warnings.Add(message);
            }
        });
        return new ExtensionDispatchTrackingParticipant(root, captureArguments: false, tracker, getChildren);
    }

    private static void Run(Activity root, ExtensionDispatchTrackingParticipant participant)
    {
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(participant);
        invoker.Invoke(TimeSpan.FromSeconds(30));
    }

    private int RecordedEvents(string state) => _recording.Events.Count(e => e.State == state);

    [Theory]
    [InlineData(FailAt.AppliesTo)]
    [InlineData(FailAt.OnBeforeExecute)]
    [InlineData(FailAt.OnAfterExecute)]
    public void FailingExtension_DoesNotAbortWorkflow_AndOtherExtensionsGetEveryEvent(FailAt failAt)
    {
        SuperExtensions.Register(new ThrowingExtension("Bad", failAt));
        SuperExtensions.Register(_recording);
        var root = Workflow(messages: 3);

        Run(root, Participant(root));

        Assert.Equal(3, RecordedEvents("Executing"));
        Assert.Equal(3, RecordedEvents("Closed"));
        Assert.NotEmpty(_warnings);
        Assert.All(_warnings, w => Assert.Contains("'Bad'", w));
        Assert.Contains(_warnings, w => w.Contains(failAt.ToString()) && w.Contains(nameof(InvalidOperationException)));
    }

    [Fact]
    public void ThrowingAppliesTo_UnderSuperInitialize_DoesNotAbortWorkflow()
    {
        // The production path: Super Initialize attaches the dispatcher to the running workflow.
        SuperExtensions.Register(new ThrowingExtension("Bad", FailAt.AppliesTo));
        SuperExtensions.Register(_recording);

        new WorkflowInvoker(Workflow(messages: 2, withSuperInitialize: true)).Invoke(TimeSpan.FromSeconds(30));

        Assert.Equal(2, RecordedEvents("Executing"));
        Assert.Equal(2, RecordedEvents("Closed"));
    }

    [Fact]
    public void ThrowingConstructor_IsSkippedByDiscovery()
    {
        SuperExtensions.Register(_recording);

        new WorkflowInvoker(Workflow(messages: 1, withSuperInitialize: true)).Invoke(TimeSpan.FromSeconds(30));

        Assert.DoesNotContain(SuperExtensions.All, e => e.Name == "ThrowingConstructor");
        Assert.Equal(1, RecordedEvents("Closed"));
    }

    [Fact]
    public void ExtensionFailingEveryCall_IsDisabledAfterThreshold_WithOneDisabledWarning()
    {
        const int threshold = 3;
        var bad = new ThrowingExtension("Bad", FailAt.Callbacks);
        SuperExtensions.Register(bad);
        SuperExtensions.Register(_recording);
        var root = Workflow(messages: 10);
        var participant = Participant(root, threshold);

        Run(root, participant);

        // Calls 1-3 fail (Message 1 before/after, Message 2 before), then the breaker opens.
        Assert.Equal(threshold, bad.Calls);
        Assert.Equal(threshold + 1, _warnings.Count);
        Assert.Single(_warnings, w => w.Contains("disabled for the rest of this run"));
        Assert.Equal(10, RecordedEvents("Closed"));

        var health = Assert.Single(participant.Failures.Snapshot());
        Assert.Equal(new ExtensionHealth("Bad", threshold, threshold, Disabled: true), health);
    }

    [Fact]
    public void IntermittentFailures_KeepTheExtension_AndAreRateLimited()
    {
        const int threshold = 3;
        var bad = new ThrowingExtension("Flaky", FailAt.Callbacks, shouldFail: call => call % 2 == 1);
        SuperExtensions.Register(bad);
        var root = Workflow(messages: 10);
        var participant = Participant(root, threshold);

        Run(root, participant);

        // Successes in between reset the consecutive count, so the breaker never opens.
        Assert.Equal(20, bad.Calls);
        Assert.Equal(threshold, _warnings.Count);
        Assert.Contains("counted but not logged", _warnings[^1]);
        var health = Assert.Single(participant.Failures.Snapshot());
        Assert.Equal(10, health.Failures);
        Assert.False(health.Disabled);
    }

    [Fact]
    public void ActivityMapFailure_DoesNotAbortWorkflow()
    {
        SuperExtensions.Register(_recording);
        var root = Workflow(messages: 2);
        var participant = Participant(root, getChildren: _ => throw new InvalidOperationException("cannot inspect"));

        Run(root, participant);

        // The map is built once, so the failure is logged once rather than on every record.
        var warning = Assert.Single(_warnings);
        Assert.Contains("activity map", warning);
        Assert.Equal(1, participant.Failures.DispatcherFailures);
    }

    [Fact]
    public void FatalExceptions_AreNotContained()
    {
        Assert.True(ExceptionGuard.IsFatal(new OutOfMemoryException()));
        Assert.True(ExceptionGuard.IsFatal(new InsufficientMemoryException()));
        Assert.False(ExceptionGuard.IsFatal(new InvalidOperationException()));
        Assert.False(ExceptionGuard.IsFatal(new NullReferenceException()));
    }

    [Theory]
    [InlineData(null, ExtensionFailureTracker.DefaultThreshold)]
    [InlineData(5, 5)]
    [InlineData(0, ExtensionFailureTracker.DefaultThreshold)]
    [InlineData(-2, ExtensionFailureTracker.DefaultThreshold)]
    [InlineData("7", 7)]
    [InlineData("many", ExtensionFailureTracker.DefaultThreshold)]
    public void FailureThreshold_IsReadFromProjectSettings(object? configured, int expected)
    {
        var values = new Dictionary<string, object>();
        if (configured is not null)
        {
            values[SuperExtensionsSettingKeys.FailureThreshold] = configured;
        }

        Assert.Equal(expected, SuperExtensionsSettings.ReadFailureThreshold(new DictionarySettingsReader(values)));
        Assert.Equal(ExtensionFailureTracker.DefaultThreshold, SuperExtensionsSettings.ReadFailureThreshold(null));
    }

    [Fact]
    public void DesignRegistration_AddsFailureThresholdSetting()
    {
        var settings = new StubSettingsService();

        SuperExtensionsDesignRegistration.Register(settings);

        Assert.Equal(SuperExtensionsSettingKeys.Category, Assert.Single(settings.Categories).Key);
        var threshold = Assert.IsType<SingleValueEditorDescription<int>>(Assert.Single(settings.Settings));
        Assert.Equal(SuperExtensionsSettingKeys.FailureThreshold, threshold.Key);
        Assert.Equal(ExtensionFailureTracker.DefaultThreshold, threshold.DefaultValue);
    }
}
