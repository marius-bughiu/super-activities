using System.Activities;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using TraceEventType = System.Diagnostics.TraceEventType;
using System.Reflection;
using System.Xaml;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class ActivityRulesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("[]")]
    public void NoRulesKeepsExistingCaptureAndTelemetry(string? text)
    {
        var defaults = ActivityRules.Parse(text).For(new WriteLine());
        Assert.Equal(ActivityTelemetryLevel.Inherit, defaults.Level);
        Assert.True(defaults.ShouldEmit("Closed"));
        Assert.True(defaults.AllowsArgument("Text"));
        Assert.False(defaults.ScreenshotRequested);
        Assert.Null(defaults.Milestone);
    }

    [Fact]
    public void FirstRuleMatchingEverySelectorWinsAndDoesNotMutateTheDefinition()
    {
        var rules = ActivityRules.Parse("""
            [
              {"type":"System.Activities.Statements.WriteLine","displayName":"Order ?.*","screenshot":true,"milestone":"Paid"},
              {"type":"System.Activities.Statements.WriteLine","level":"Off"},
              {"displayName":"Order *","level":"Errors"}
            ]
            """);
        var activity = new WriteLine { DisplayName = "Order 4.12" };
        var match = rules.For(activity);
        Assert.True(match.ScreenshotRequested);
        Assert.Equal("Paid", match.Milestone);
        Assert.Same(match, rules.For(activity));
        Assert.Equal(0, System.Xaml.AttachablePropertyServices.GetAttachedPropertyCount(activity));
        Assert.Equal(ActivityTelemetryLevel.Off, rules.For(new WriteLine { DisplayName = "order 4.12" }).Level);
        Assert.Equal(ActivityTelemetryLevel.Off, rules.For(new WriteLine { DisplayName = "Order 4012" }).Level);
        var error = rules.For(new Sequence { DisplayName = "Order 4.12" });
        Assert.False(error.ScreenshotRequested);
        Assert.True(error.ShouldEmit("Faulted"));
        Assert.False(error.ShouldEmit("Canceled"));
        var unmatched = rules.For(new Sequence());
        Assert.False(unmatched.AllowsArgument("Text"));
        Assert.True(unmatched.ShouldEmit("Closed"));
        Assert.False(unmatched.ScreenshotRequested);
    }

    // Telemetry shows a generic activity by the name of its definition or with its type arguments.
    [Fact]
    public void ATypeSelectorMatchesAGenericActivityWithOrWithoutItsTypeArguments()
    {
        static bool Matches(string type, Activity activity) =>
            ActivityRules.Parse($$"""[{"type":"{{type}}","level":"Off"}]""").For(activity).Level == ActivityTelemetryLevel.Off;
        const string name = "System.Activities.Statements.ForEach`1";
        Assert.True(Matches(name, new ForEach<int>()));
        Assert.True(Matches(name, new ForEach<string>()));
        Assert.True(Matches(typeof(ForEach<int>).FullName!, new ForEach<int>()));
        Assert.False(Matches(typeof(ForEach<int>).FullName!, new ForEach<string>()));
        Assert.False(Matches("System.Activities.Statements.ForEach", new ForEach<int>()));
        Assert.False(Matches(name, new ParallelForEach<int>()));
    }

    [Fact]
    public void ASecurityEventIsARuleOfItsOwnAndSurvivesTheRunsPolicies()
    {
        var rules = ActivityRules.Parse("""
            [{"displayName":"Upload","securityEvent":"http.request"},{"displayName":"Move","securityEvent":"off","milestone":"Password=hidden"}]
            """);
        var upload = rules.For(new WriteLine { DisplayName = "Upload" });
        Assert.Equal("http.request", upload.SecurityEvent);
        Assert.Equal("http.request", upload.WithDefault(ActivityTelemetryLevel.Errors).SecurityEvent);
        var move = rules.For(new WriteLine { DisplayName = "Move" });
        var policy = ValueRedaction.FromSettings(new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"drop","patterns":["hidden"]}"""
        }));
        Assert.Null(move.SafeFor(policy).Milestone);
        Assert.Equal("off", move.SafeFor(policy).SecurityEvent);
        Assert.Null(rules.For(new WriteLine()).SecurityEvent);
    }

    [Fact]
    public void StandardWorkflowRoundTripsWithoutSerializingAnyRuleOrSuperMember()
    {
        var root = new Sequence { Activities = { new WriteLine { DisplayName = "Send order", Text = "running" } } };
        // CoreWF can initialize empty arguments on first execution. Compare two executed definitions.
        WorkflowInvoker.Invoke(root);
        var baseline = XamlServices.Save(root);
        var observer = new Recorder();
        var settings = Reader("""[{"displayName":"Send *","milestone":"Order sent"}]""");
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], projectSettings: settings).Invoke();
        Assert.Equal("Order sent", Assert.Single(observer.Records).Settings.Milestone);
        var saved = XamlServices.Save(root);
        Assert.Equal(baseline, saved);
        Assert.DoesNotContain("Super", saved);
        using var plain = new StringReader(saved);
        WorkflowInvoker.Invoke(ActivityXamlServices.Load(plain));
    }

    [Fact]
    public void AStrippedIdRefDoesNotMatchTheRuntimeActivityId()
    {
        var activity = new Sequence();
        WorkflowInspectionServices.CacheMetadata(activity);
        Assert.NotEmpty(activity.Id);
        var rules = ActivityRules.Parse($$"""[{"idRef":"{{activity.Id}}","screenshot":true}]""");
        Assert.False(rules.For(activity).ScreenshotRequested);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[null]")]
    [InlineData("""[{"displayName":"*"}]""")]
    [InlineData("""[{"level":"Off"}]""")]
    [InlineData("""[{"type":" ","level":"Off"}]""")]
    [InlineData("""[{"type":"A","level":"off"}]""")]
    [InlineData("""[{"type":"A","level":"Span+Arguments"}]""")]
    [InlineData("""[{"type":"A","level":"Off","arguments":["Text"]}]""")]
    [InlineData("""[{"type":"A","arguments":"Text"}]""")]
    [InlineData("""[{"type":"A","arguments":[1]}]""")]
    [InlineData("""[{"type":"A","screenshot":"true"}]""")]
    [InlineData("""[{"type":"A","screenshot":true,"screenshot":false}]""")]
    [InlineData("""[{"type":"A","securityEvent":"unknown"}]""")]
    [InlineData("""[{"type":"A","securityEvent":"run.started"}]""")]
    [InlineData("""[{"type":"A","securityEvent":true}]""")]
    [InlineData("""[{"displayName":"*","arguments":["Text"]},{"type":"B","typo":1}]""")]
    public void StudioRejectsInvalidRulesAndRuntimeSuppressesTelemetry(string json)
    {
        var service = new StubSettingsService();
        SuperExtensionsDesignRegistration.Register(service);
        var editor = Assert.Single(service.Settings.OfType<SingleValueEditorDescription<string>>(),
            s => s.Key == SuperExtensionsSettingKeys.ActivityRules);
        Assert.Empty(editor.Validate(""));
        Assert.Empty(editor.Validate("""[{"type":"A","screenshot":false}]"""));
        Assert.NotEmpty(editor.Validate(json));

        var settings = ActivityRules.Read(Reader(json), null).For(new WriteLine());
        Assert.False(settings.ShouldEmit("Faulted"));
        Assert.False(settings.AllowsArgument("Text"));
        Assert.False(settings.ScreenshotRequested);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadFailuresLogOnlyOneGenericWarningToTheCurrentRobot(bool throws)
    {
        var host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        IActivitiesSettingsReader reader = throws ? new BrokenReader() : Reader("unprintable details");
        var rules = ActivityRules.Read(reader, host);
        foreach (var activity in new Activity[] { new Sequence(), new WriteLine() })
            Assert.Equal(ActivityTelemetryLevel.Off, rules.For(activity).Level);
        var warning = Assert.Single(((RecordingExecutorRuntime)host).Entries);
        Assert.Equal(TraceEventType.Warning, warning.Level);
        Assert.Contains("Activity rules", warning.Message);
        Assert.DoesNotContain("unprintable", warning.Message);
    }

    [Fact]
    public void AFilteredOutKeyCanStillProtectItsValue()
    {
        var policy = CapturePolicy.Create(Reader("""[{"displayName":"*","arguments":["Value"]}]"""), null);
        var activity = new Assign<string>();
        var values = new Dictionary<string, object?> { ["Key"] = "Authorization", ["Value"] = "withhold this" };
        Assert.Equal(ValueRedaction.RedactedValue, Assert.Single(policy.Filter(activity, values)).Value);
        values["Key"] = "Accept";
        Assert.Equal("withhold this", Assert.Single(policy.Filter(activity, values)).Value);
    }

    [Fact]
    public void AllowListsNarrowCaptureForEveryObserverAndOnlyForThisRun()
    {
        var root = new Sequence
        {
            Activities = { Probe.Create("Keep"), Probe.Create("Other"), new Probe { DisplayName = "Private", Private = true, Message = "hidden" } }
        };
        var first = new Recorder();
        var second = new Recorder();
        const string rules = """
            [
              {"displayName":"Keep","arguments":["Message","when","Password","Fetched"],"milestone":"Accepted","screenshot":true},
              {"displayName":"Private","arguments":["Message"]}
            ]
            """;
        new WorkflowInvoker(root).UseSuperExtensions(root, [first, second], true, Reader(rules)).Invoke();
        foreach (var observer in new[] { first, second })
        {
            Assert.Equal(3, observer.Records.Count);
            var keep = observer.Records[0];
            Assert.True(keep.Settings.ScreenshotRequested);
            Assert.Equal("Accepted", keep.Settings.Milestone);
            Assert.Equal("Message", Assert.Single(keep.Arguments).Key);
            Assert.Empty(observer.Records[1].Arguments);
            Assert.Empty(observer.Records[2].Arguments);
        }

        var next = new Recorder();
        new WorkflowInvoker(root).UseSuperExtensions(root, [next], true).Invoke();
        Assert.False(next.Records[0].Settings.ScreenshotRequested);
        Assert.Null(next.Records[0].Settings.Milestone);
        Assert.Contains("When", next.Records[0].Arguments.Keys);
    }

    private static DictionarySettingsReader Reader(string json) =>
        new(new Dictionary<string, object> { [SuperExtensionsSettingKeys.ActivityRules] = json });

    private sealed class BrokenReader : IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value) => throw new InvalidOperationException("unprintable details");
    }

    private sealed class Recorder : IActivityExtension
    {
        public string Name { get; } = Guid.NewGuid().ToString();
        public bool AppliesTo(Activity activity) => activity is Probe or WriteLine;
        public List<ExtensionExecutionContext> Records { get; } = new();
        public void OnBeforeExecute(ExtensionExecutionContext context) { }
        public void OnAfterExecute(ExtensionExecutionContext context) => Records.Add(context);
    }
}
