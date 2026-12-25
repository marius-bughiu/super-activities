using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.ComponentModel;
using System.Reflection;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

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

    public void Dispose()
    {
        SuperExtensions.Clear();
    }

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
        Func<Activity, IEnumerable<Activity>>? getChildren = null,
        Action<string, TraceEventType>? log = null)
    {
        var tracker = new ExtensionFailureTracker(threshold, log ?? ((message, level) =>
        {
            if (level == TraceEventType.Warning)
            {
                _warnings.Add(message);
            }
        }));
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
    [InlineData(FailAt.OnActivityStarted)]
    [InlineData(FailAt.OnActivityClosed)]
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
    public void ThrowingAppliesTo_WithDesignTimeEnabled_DoesNotBreakPropertiesOrValidation()
    {
        // With the design-time type descriptor registered, CoreWF's validation reads activity properties
        // through it, which calls AppliesTo outside the dispatcher.
#pragma warning disable CS0618 // Exercise the legacy TypeDescriptor.
        SuperExtensions.EnableDesignTime();
#pragma warning restore CS0618
        SuperExtensions.Register(new ThrowingExtension("Bad", FailAt.AppliesTo));
        SuperExtensions.Register(_recording);

        var properties = TypeDescriptor.GetProperties(new WriteMessage());
        Assert.NotNull(properties.Find("MaxRetries", ignoreCase: false));

        var root = Workflow(messages: 2);
        Run(root, Participant(root));
        Assert.Equal(2, RecordedEvents("Closed"));
    }

    [Fact]
    public void ThrowingConstructor_IsSkippedByDiscovery()
    {
        SuperExtensions.Register(_recording);

        var extensions = ExtensionDiscovery.Discover([typeof(ThrowingConstructorExtension).Assembly]);
        var root = Workflow(messages: 1, withSuperInitialize: true);
        new WorkflowInvoker(root).UseSuperExtensions(root, extensions).Invoke(TimeSpan.FromSeconds(30));

        Assert.DoesNotContain(extensions, e => e.Name == "ThrowingConstructor");
        Assert.Equal(1, RecordedEvents("Closed"));
    }

    [Fact]
    public void CallbackFailingEveryTime_IsDisabledAfterThreshold_EvenWhenOtherCallsSucceed()
    {
        const int threshold = 3;
        var bad = new ThrowingExtension("Bad", FailAt.OnActivityClosed);
        SuperExtensions.Register(bad);
        SuperExtensions.Register(_recording);
        var root = Workflow(messages: 10);
        var participant = Participant(root, threshold);

        Run(root, participant);

        // OnActivityStarted keeps succeeding, but OnActivityClosed has its own streak.
        Assert.Equal(threshold, bad.Calls);
        Assert.Equal(threshold + 1, _warnings.Count);
        Assert.Single(_warnings, w => w.Contains("disabled for the rest of this run"));
        Assert.Equal(10, RecordedEvents("Closed"));
        Assert.Equal(new ExtensionHealth("Bad", threshold, threshold, Disabled: true), Assert.Single(participant.Failures.Snapshot()));
    }

    [Fact]
    public void AppliesToFailingEveryTime_IsDisabledAfterThreshold_WithAtMostThresholdPlusOneWarnings()
    {
        const int threshold = 3;
        var bad = new ThrowingExtension("Bad", FailAt.AppliesTo);
        SuperExtensions.Register(bad);
        var root = Workflow(messages: 10);
        var participant = Participant(root, threshold);

        Run(root, participant);

        // Calls are not counted here: with design time enabled, validation also calls AppliesTo.
        Assert.True(participant.Failures.IsDisabled(bad));
        Assert.Equal(threshold, Assert.Single(participant.Failures.Snapshot()).Failures);
        Assert.Equal(threshold + 1, _warnings.Count);
        Assert.Single(_warnings, w => w.Contains("disabled for the rest of this run"));
    }

    [Fact]
    public void AppliesToReturningFalse_EndsTheFailureStreak()
    {
        // AppliesTo throws for odd-numbered messages (Executing and Closed: two failures in a row) and
        // returns false for everything else, which ends the streak before it reaches the threshold.
        const int threshold = 3;
        static bool IsOdd(Activity activity) =>
            activity is WriteMessage && int.Parse(activity.DisplayName.Split(' ')[^1]) % 2 == 1;
        var bad = new ThrowingExtension("Picky", FailAt.None,
            appliesTo: activity => IsOdd(activity) ? throw new InvalidOperationException("odd message") : false);
        SuperExtensions.Register(bad);
        var root = Workflow(messages: 10);
        var participant = Participant(root, threshold);

        Run(root, participant);

        var health = Assert.Single(participant.Failures.Snapshot());
        Assert.Equal(10, health.Failures);
        Assert.False(health.Disabled);
        Assert.Equal(threshold, _warnings.Count);
        Assert.Contains("counted but not logged", _warnings[^1]);
    }

    [Fact]
    public void IntermittentFailures_KeepTheExtension_AndAreRateLimited()
    {
        const int threshold = 3;
        var bad = new ThrowingExtension("Flaky", FailAt.OnActivityClosed, shouldFail: call => call % 2 == 1);
        SuperExtensions.Register(bad);
        var root = Workflow(messages: 10);
        var participant = Participant(root, threshold);

        Run(root, participant);

        Assert.Equal(10, bad.Calls);
        var health = Assert.Single(participant.Failures.Snapshot());
        Assert.Equal(5, health.Failures);
        Assert.False(health.Disabled);
        Assert.Equal(threshold, _warnings.Count);
        Assert.Contains("counted but not logged", _warnings[^1]);
    }

    [Fact]
    public void ExceptionWhoseMessageThrows_IsContained()
    {
        SuperExtensions.Register(new ThrowingExtension("Hostile", FailAt.OnActivityStarted, createException: _ => new HostileException()));
        SuperExtensions.Register(_recording);
        var root = Workflow(messages: 2);

        Run(root, Participant(root));

        Assert.Equal(2, RecordedEvents("Executing"));
        Assert.Equal(2, RecordedEvents("Closed"));
        Assert.Contains(_warnings, w => w.Contains(nameof(HostileException)) && w.Contains("(message unavailable)"));
    }

    [Fact]
    public void ThrowingLogSink_DoesNotAbortWorkflow()
    {
        SuperExtensions.Register(new ThrowingExtension("Bad", FailAt.OnActivityStarted));
        SuperExtensions.Register(_recording);
        var root = Workflow(messages: 2);

        Run(root, Participant(root, log: (_, _) => throw new InvalidOperationException("log unavailable")));

        // The failing extension is registered first, so a throwing log would cost the next one its events.
        Assert.Equal(2, RecordedEvents("Executing"));
        Assert.Equal(2, RecordedEvents("Closed"));
    }

    [Fact]
    public void UseSuperExtensions_GivesEachInvocationFreshBreakerState()
    {
        // OnActivityStarted is only ever called by the dispatcher, so Calls counts dispatcher calls alone.
        var bad = new ThrowingExtension("Bad", FailAt.OnActivityStarted);
        SuperExtensions.Register(bad);
        var root = Workflow(messages: 12);
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root);

        invoker.Invoke(TimeSpan.FromSeconds(30));
        Assert.Equal(ExtensionFailureTracker.DefaultThreshold, bad.Calls);

        // A reused invoker must not inherit the disabled extension from the first run.
        invoker.Invoke(TimeSpan.FromSeconds(30));
        Assert.Equal(2 * ExtensionFailureTracker.DefaultThreshold, bad.Calls);
    }

    [Fact]
    public void ActivityMapFailure_SkipsOnlyThatSubtree()
    {
        SuperExtensions.Register(_recording);
        var root = new Sequence
        {
            Activities =
            {
                new WriteMessage { DisplayName = "Before", Message = new InArgument<string>("hi") },
                new Sequence { DisplayName = "Broken", Activities = { new WriteMessage { DisplayName = "Hidden", Message = new InArgument<string>("hi") } } },
                new WriteMessage { DisplayName = "After", Message = new InArgument<string>("hi") },
            },
        };
        var participant = Participant(root, getChildren: activity => activity.DisplayName == "Broken"
            ? throw new InvalidOperationException("cannot inspect")
            : WorkflowInspectionServices.GetActivities(activity));

        Run(root, participant);

        Assert.Equal(new[] { "Before", "After" }, _recording.Events.Where(e => e.State == "Closed").Select(e => e.Name));
        // The map is built once, so the failure is logged once rather than on every record.
        Assert.Contains("'Broken'", Assert.Single(_warnings));
        Assert.Equal(1, participant.Failures.DispatcherFailures);
    }

    [Fact]
    public void TerminalRecordContainsDisposalFailureAfterConfigurationFails()
    {
        var owned = new ThrowOnRelease();
        var registry = new ExtensionRegistry.Builder([]);
        registry.AddOwned(owned);
        var settings = new RunConfiguration(new DictionarySettingsReader(new() { ["Super.Test"] = "asset:Missing" }));
        var id = Guid.NewGuid();
        var participant = Participant(Workflow(1));
        participant.Initialize(registry.Seal(), id, JobInformation.Empty, null, settings);
        Assert.Throws<ConfigurationFailure>(() => settings.TryGetValue("Super.Test", out string _));

        // Call Track directly so a regression reports the escaping exception
        // without leaving a CoreWF tracking flush waiting forever.
        var track = participant.GetType().GetMethod("Track", BindingFlags.NonPublic | BindingFlags.Instance)!
            .CreateDelegate<Action<TrackingRecord, TimeSpan>>(participant);
        var completed = new WorkflowInstanceRecord(id, 1, "test", WorkflowInstanceStates.Completed);
        track(completed, TimeSpan.FromSeconds(1));
        track(completed, TimeSpan.FromSeconds(1));
        Assert.Equal(1, owned.Disposals);
        Assert.Equal(1, participant.Failures.DispatcherFailures);
        Assert.Contains(nameof(OutOfMemoryException), Assert.Single(_warnings));
    }

    private sealed class ThrowOnRelease : IActivityExtension, IDisposable
    {
        public string Name => "Throw on release";
        public bool AppliesTo(Activity activity) => false;
        public int Disposals { get; private set; }
        public void Dispose()
        {
            Disposals++;
            throw new OutOfMemoryException("simulated");
        }
    }

    [Fact]
    public void OutOfMemoryInExtension_DisablesItAtOnce_AndWorkflowCompletes()
    {
        // Letting it escape Track would hang the run: CoreWF never completes the tracking flush.
        var bad = new ThrowingExtension("Hungry", FailAt.OnActivityStarted, createException: _ => new OutOfMemoryException("simulated"));
        SuperExtensions.Register(bad);
        SuperExtensions.Register(_recording);
        var root = Workflow(messages: 3);
        var participant = Participant(root);

        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(participant);
        invoker.Invoke(TimeSpan.FromSeconds(10));

        Assert.Equal(1, bad.Calls);
        Assert.True(participant.Failures.IsDisabled(bad));
        Assert.Equal(2, _warnings.Count);
        Assert.Contains(nameof(OutOfMemoryException), _warnings[1]);
        Assert.Equal(3, RecordedEvents("Executing"));
        Assert.Equal(3, RecordedEvents("Closed"));
    }

    [Fact]
    public void ThrowingPropertiesOrDeclaringType_AreSkippedByTheDesignTimeDescriptor()
    {
#pragma warning disable CS0618 // Exercise the legacy TypeDescriptor.
        SuperExtensions.EnableDesignTime();
#pragma warning restore CS0618
        var foo = new[] { new ExtensionPropertyDefinition("Foo", typeof(int)) };
        SuperExtensions.Register(new ThrowingExtension("NoProperties", FailAt.None, properties: foo) { ThrowOnProperties = true });
        SuperExtensions.Register(new ThrowingExtension("NoType", FailAt.None, properties: foo) { ThrowOnDeclaringType = true });
        SuperExtensions.Register(_recording);

        var properties = TypeDescriptor.GetProperties(new WriteMessage());

        Assert.NotNull(properties.Find("MaxRetries", ignoreCase: false));
        Assert.Null(properties.Find("Foo", ignoreCase: false));

        // Validation reads every property through the descriptor; the run must still start.
        var root = Workflow(messages: 2);
        Run(root, Participant(root));
        Assert.Equal(2, RecordedEvents("Closed"));
    }

    [Fact]
    public void DesignTimeFailures_AreLoggedOncePerExtension()
    {
        var host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        using (new RuntimeScope(host))
        {
#pragma warning disable CS0618 // Exercise the legacy TypeDescriptor.
            SuperExtensions.EnableDesignTime();
#pragma warning restore CS0618
            var foo = new[] { new ExtensionPropertyDefinition("Foo", typeof(int)) };
            SuperExtensions.Register(new ThrowingExtension("BadCheck", FailAt.AppliesTo));
            SuperExtensions.Register(new ThrowingExtension("BadProperties", FailAt.None, properties: foo) { ThrowOnProperties = true });

            // The property grid and workflow validation read properties again and again.
            for (int i = 0; i < 5; i++)
            {
                TypeDescriptor.GetProperties(new WriteMessage());
            }

            var messages = ((RecordingExecutorRuntime)(object)host).Messages;
            Assert.Single(messages, m => m.Contains("in AppliesTo"));
            Assert.Single(messages, m => m.Contains("in Properties"));
            Assert.Equal(2, messages.Count);
        }
    }

    [Fact]
    public void ConfiguredThreshold_ReachesTheBreaker()
    {
        var settings = new DictionarySettingsReader(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.FailureThreshold] = 3,
        });
        var bad = new ThrowingExtension("Bad", FailAt.OnActivityStarted);
        var root = Workflow(messages: 10);

        new WorkflowInvoker(root).UseSuperExtensions(root, [bad], projectSettings: settings).Invoke(TimeSpan.FromSeconds(30));

        Assert.Equal(3, bad.Calls);
    }

    [Fact]
    public void LoweringTheThreshold_AfterFailuresWereLogged_StillEndsWithOneNotice()
    {
        // Super Initialize may lower the threshold once the run's settings are known, after failures were logged.
        var tracker = new ExtensionFailureTracker(10, (message, _) => _warnings.Add(message));
        var flaky = new ThrowingExtension("Flaky", FailAt.None);
        const string call = nameof(IActivityExtension.OnActivityStarted);
        for (int n = 0; n < 3; n++)
        {
            tracker.RecordFailure(flaky, call, $"Message {n}", new InvalidOperationException("boom"));
            tracker.RecordSuccess(flaky, call);
            tracker.RecordDispatcherFailure("mapping", new InvalidOperationException("boom"));
        }

        tracker.Threshold = 2;
        for (int n = 3; n < 5; n++)
        {
            tracker.RecordFailure(flaky, call, $"Message {n}", new InvalidOperationException("boom"));
            tracker.RecordSuccess(flaky, call);
            tracker.RecordDispatcherFailure("mapping", new InvalidOperationException("boom"));
        }

        // Three logged failures each, then one more saying the rest are only counted, then nothing.
        Assert.Equal(8, _warnings.Count);
        Assert.Single(_warnings, w => w.Contains("'Flaky'") && w.Contains("counted but not logged"));
        Assert.Single(_warnings, w => w.Contains("dispatcher error") && w.Contains("counted but not logged"));
        Assert.False(Assert.Single(tracker.Snapshot()).Disabled);
    }

    [Fact]
    public void ExtensionWhoseNameThrows_IsReportedByTypeName()
    {
        var tracker = new ExtensionFailureTracker(3, (message, _) => _warnings.Add(message));
        var nameless = new ThrowingExtension("Nameless", FailAt.None) { ThrowOnName = true };

        tracker.RecordFailure(nameless, nameof(IActivityExtension.OnActivityStarted), "Message 1", new InvalidOperationException("boom"));

        Assert.Contains(typeof(ThrowingExtension).FullName!, Assert.Single(_warnings));
        Assert.Equal(typeof(ThrowingExtension).FullName, Assert.Single(tracker.Snapshot()).Name);
    }

    [Fact]
    public void FatalExceptions_AreClassified()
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
    public void DesignRegistration_AddsSuperExtensionsSettings()
    {
        var settings = new StubSettingsService();

        SuperExtensionsDesignRegistration.Register(settings);

        Assert.Equal(SuperExtensionsSettingKeys.Category, Assert.Single(settings.Categories).Key);
        var ints = settings.Settings.OfType<SingleValueEditorDescription<int>>().ToDictionary(s => s.Key);
        Assert.Equal(ExtensionFailureTracker.DefaultThreshold, ints[SuperExtensionsSettingKeys.FailureThreshold].DefaultValue);
        Assert.Equal(ValueRedaction.DefaultMaxLength, ints[SuperExtensionsSettingKeys.MaxValueLength].DefaultValue);
        var bools = settings.Settings.OfType<SingleValueEditorDescription<bool>>().ToDictionary(s => s.Key);
        Assert.False(bools[SuperExtensionsSettingKeys.FailJobOnAttachFailure].DefaultValue);
        Assert.False(bools[SuperExtensionsSettingKeys.CaptureOutputArguments].DefaultValue);
        var strings = settings.Settings.OfType<SingleValueEditorDescription<string>>().ToDictionary(s => s.Key);
        Assert.Equal(string.Empty, strings[SuperExtensionsSettingKeys.AllowedExtensionTypes].DefaultValue);
        Assert.Equal(string.Empty, strings[SuperExtensionsSettingKeys.ActivityRules].DefaultValue);
        Assert.Equal(string.Empty, strings[SuperExtensionsSettingKeys.SensitiveNames].DefaultValue);
        Assert.Equal(string.Empty, strings[SuperExtensionsSettingKeys.SensitiveTypes].DefaultValue);
        var policy = strings[SuperExtensionsSettingKeys.RedactionPolicy];
        Assert.Equal(string.Empty, policy.DefaultValue);
        Assert.Empty(policy.Validate("""{"mode":"mask","allowListOnly":true}"""));
        Assert.NotEmpty(policy.Validate("""{"mode":"plaintext"}"""));
        Assert.Empty(policy.Validate("asset:Rules"));
        var key = strings[SuperExtensionsSettingKeys.RedactionHmacKey];
        Assert.Empty(key.Validate("asset:Key"));
        Assert.NotEmpty(key.Validate("literal"));
        Assert.NotEmpty(key.Validate("asset: "));
        Assert.Equal(string.Empty, strings[SuperExtensionsSettingKeys.OutboundHttp].DefaultValue);
        Assert.Equal(string.Empty, strings[SuperExtensionsSettingKeys.ProxyPassword].DefaultValue);
        Assert.True(bools[SuperExtensionsSettingKeys.TraceIdFromJobKey].DefaultValue);
        var automatic = strings[SuperExtensionsSettingKeys.AutomaticAttach];
        Assert.Equal("Linked", automatic.DefaultValue);
        Assert.All(["Linked", "always", " Never "], value => Assert.Empty(automatic.Validate(value)));
        Assert.All(["", "1", "Sometimes"], value => Assert.NotEmpty(automatic.Validate(value)));
        Assert.False(bools[SuperExtensionsSettingKeys.AiPreviews].DefaultValue);
        Assert.Equal(18, settings.Settings.Count);
    }
}
