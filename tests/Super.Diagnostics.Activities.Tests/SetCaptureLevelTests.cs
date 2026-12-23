using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Activities.ViewModels;
using System.Activities.XamlIntegration;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xaml;
using Super.Diagnostics.Activities.ViewModels;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Robot.Activities.Api;
using Xunit;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.Diagnostics.Activities.Tests;

public sealed class SetCaptureLevelTests : IDisposable
{
    private const string Override = "SUPER_EXTENSIONS_CAPTURE_LEVEL";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private readonly DirectoryInfo _folder = FlightFilesTests.TemporaryFolder();

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Override, null);
        FlightTargetTests.ClearFlightSettings();
        _folder.Delete(recursive: true);
    }

    [Theory]
    [InlineData(ActivityTelemetryLevel.Off, false)]
    [InlineData(ActivityTelemetryLevel.Summary, false)]
    [InlineData(ActivityTelemetryLevel.Errors, false)]
    [InlineData(ActivityTelemetryLevel.Span, true)]
    [InlineData(ActivityTelemetryLevel.SpanWithArguments, true)]
    [InlineData(ActivityTelemetryLevel.Inherit, true)]
    public void OnlyTheBodyRunsAtTheLevelOfTheScope(ActivityTelemetryLevel level, bool inside)
    {
        var root = Workflow(Step("Before"), Scope(level, Step("Inside"), Step("Inside too")), Step("After"));
        Assert.Equal(inside ? ["Before", "Inside", "Inside too", "After"] : ["Before", "After"], Record(root));
        // The same definition can run again.
        Assert.Contains("After", Record(root));
    }

    [Fact]
    public void AFaultInTheBodyLeavesTheNextStepsAtTheirOwnLevel()
    {
        var root = Workflow(Step("Before"),
            Catch(Scope(ActivityTelemetryLevel.Off, Step("Inside"), Fail("Broken")), Step("Handler")), Step("After"));
        Assert.Equal(["Before", "Handler", "After"], Record(root));

        root = Workflow(Catch(Scope(ActivityTelemetryLevel.Errors, Step("Inside"), Fail("Broken")), Step("Handler")), Step("After"));
        Assert.Equal(["Broken", "Handler", "After"], Record(root));
    }

    [Fact]
    public void AScopeCanAlsoRaiseALowerLevel()
    {
        var root = Workflow(Step("Before"), Scope(ActivityTelemetryLevel.Span, Step("Inside")), Step("After"));
        Assert.Equal(["Inside"], Record(root, Rules("""[{"displayName":"*","level":"Errors"}]""")));
    }

    [Fact]
    public void ParallelBranchesKeepTheirOwnLevels()
    {
        // The timers let the branches take turns while both scopes are open.
        Activity Branch(string name, ActivityTelemetryLevel level) => Scope(level,
            Step(name + "1"), Wait(), Step(name + "2"), Wait(), Step(name + "3"));
        var plain = new Sequence { Activities = { Step("P1"), Wait(), Step("P2"), Wait(), Step("P3") } };
        var root = Workflow(new Parallel
        {
            Branches = { Branch("O", ActivityTelemetryLevel.Off), Branch("S", ActivityTelemetryLevel.Span), plain }
        }, Step("After"));
        Assert.Equal(["After", "P1", "P2", "P3", "S1", "S2", "S3"], Record(root).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ACanceledScopeDoesNotChangeTheRestOfTheRun()
    {
        var root = Workflow(new Parallel
        {
            CompletionCondition = true,
            Branches =
            {
                Scope(ActivityTelemetryLevel.Off, Step("Inside"), new Delay { Duration = TimeSpan.FromMinutes(1) }),
                new Sequence { Activities = { Wait(), Step("Winner") } }
            }
        }, Step("After"));
        Assert.Equal(["Winner", "After"], Record(root));
    }

    [Fact]
    public void ANestedScopeReplacesTheLevelOnlyForItsOwnBody()
    {
        var root = Workflow(Scope(ActivityTelemetryLevel.Off,
            Step("Outer"),
            Scope(ActivityTelemetryLevel.Span, Step("Inner"), Scope(ActivityTelemetryLevel.Inherit, Step("Same"))),
            Step("Outer again")), Step("After"));
        Assert.Equal(["Inner", "Same", "After"], Record(root));
    }

    [Fact]
    public void SuperScopeAndSetCaptureLevelNestInEitherOrder()
    {
        var root = Workflow(
            new SuperScope { Activities = { Step("A"), Scope(ActivityTelemetryLevel.Off, Step("B")), Step("C") } },
            Scope(ActivityTelemetryLevel.Off, new SuperScope { Activities = { Step("D") } }), Step("E"));
        Assert.Equal(["A", "C", "E"], Record(root));
    }

    // A child file that runs in the same workflow instance is part of the same activity tree. This stands in
    // for Invoke Workflow File without isolation. The real activity still needs a live check.
    [Fact]
    public void AChildWorkflowInTheSameInstanceUsesTheLevelOfItsCaller()
    {
        Activity Child() => ActivityXamlServices.Load(new StringReader("""
            <Activity x:Class="Child" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Sequence DisplayName="Child step" />
            </Activity>
            """));
        var root = Workflow(Scope(ActivityTelemetryLevel.Off, new Invoke(Child())), Step("Between"), new Invoke(Child()));
        Assert.Equal(["Between", "Child step"], Record(root).Where(name => name is "Between" or "Child step"));
    }

    [Fact]
    public void TheProcessOverrideReplacesEveryScope()
    {
        var root = Workflow(Step("Before"), Scope(ActivityTelemetryLevel.Off, Step("Inside")), Step("After"));
        Environment.SetEnvironmentVariable(Override, "Span");
        Assert.Equal(["Before", "Inside", "After"], Record(root, new RunConfiguration()));
        Environment.SetEnvironmentVariable(Override, "Off");
        Assert.Empty(Record(root, new RunConfiguration()));
    }

    [Theory]
    [InlineData(ActivityTelemetryLevel.Off, false)]
    [InlineData(ActivityTelemetryLevel.Errors, true)]
    public void AFailureSnapshotUsesTheLevelOfTheFailedStep(ActivityTelemetryLevel level, bool details)
    {
        Environment.SetEnvironmentVariable("SUPER_FAILURE_SNAPSHOT", "true");
        Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_DIRECTORY", _folder.FullName);
        var root = Workflow(Step("Before"), Scope(level, Fail("Broken step")));
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [new FlightRecorderExtension()]);
        Assert.Throws<InvalidOperationException>(() => invoker.Invoke(Limit));
        var file = Assert.Single(_folder.GetFiles());
        string json = File.ReadAllText(file.FullName);
        FailureSchemaTests.Validate(json);
        Assert.Equal(details, json.Contains("Broken step"));
    }

    [Fact]
    public void ThePathOfAFailureLeavesOutHiddenContainers()
    {
        Environment.SetEnvironmentVariable("SUPER_FAILURE_SNAPSHOT", "true");
        Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_DIRECTORY", _folder.FullName);
        var quiet = new Sequence
        {
            DisplayName = "Hidden container", Activities = { Scope(ActivityTelemetryLevel.Errors, Fail("Broken step")) }
        };
        var root = Workflow(Scope(ActivityTelemetryLevel.Off, quiet));
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [new FlightRecorderExtension()]);
        Assert.Throws<InvalidOperationException>(() => invoker.Invoke(Limit));
        using var json = JsonDocument.Parse(File.ReadAllText(Assert.Single(_folder.GetFiles()).FullName));
        Assert.Equal(["Main", "Set Capture Level", "Sequence", "Broken step"], json.RootElement.GetProperty("activityPath"u8)
            .EnumerateArray().Select(frame => frame.GetProperty("displayName"u8).GetString()!));
    }

    [Fact]
    public void RobotLogCallsAreTheSameWithAndWithoutTheScope()
    {
        List<(System.Diagnostics.TraceEventType, string)> Log(bool scope, string? level = null)
        {
            var body = new Sequence { Activities = { new Say("one"), Catch(Fail("Broken"), new Say("two")) } };
            var root = new Sequence
            {
                Activities =
                {
                    new SuperInitialize(),
                    scope ? Scope(ActivityTelemetryLevel.Off, body) : new Sequence { Activities = { body } }, new Say("three")
                }
            };
            Environment.SetEnvironmentVariable(Override, level);
            var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
            var invoker = new WorkflowInvoker(root);
            invoker.Extensions.Add(runtime);
            invoker.Invoke(Limit);
            // IDs and measured times differ between any two runs.
            return [.. ((RecordingExecutorRuntime)runtime).Entries.Select(entry => (entry.Level,
                Regex.Replace(entry.Message, "[0-9a-f]{8}-[0-9a-f-]{27}|[0-9]+(\\.[0-9]+)? ?ms", "#")))];
        }

        var plain = Log(scope: false);
        Assert.Equal(["one", "two", "three"], plain.Select(entry => entry.Item2).Where(text => text is "one" or "two" or "three"));
        Assert.Equal(plain, Log(scope: true));
        // Super reports where a setting came from. The override adds that one Super entry and nothing else.
        var changed = Log(scope: true, "Span");
        Assert.Single(changed, entry => entry.Item2.Contains("configuration Super.Extensions.CaptureLevel from Environment"));
        Assert.Equal(plain.Where(entry => !IsSuper(entry.Item2)), changed.Where(entry => !IsSuper(entry.Item2)));
        Assert.Equal(plain.Count + 1, changed.Count);
        static bool IsSuper(string text) => text.StartsWith("Super", StringComparison.Ordinal) || text.StartsWith('[');
    }

    [Fact]
    public void AScopeWithoutABodyOrWithAnUnknownLevelIsInvalid()
    {
        Assert.Contains("requires a Body", Assert.Throws<InvalidWorkflowException>(() =>
            WorkflowInvoker.Invoke(new SetCaptureLevel())).Message);
        Assert.Contains("requires a valid Level", Assert.Throws<InvalidWorkflowException>(() =>
            WorkflowInvoker.Invoke(Scope((ActivityTelemetryLevel)9, Step("Inside")))).Message);
        // Without Super Initialize the body still runs.
        WorkflowInvoker.Invoke(Scope(ActivityTelemetryLevel.Off, Step("Inside")), Limit);
    }

    [Theory]
    [InlineData(ActivityTelemetryLevel.Inherit)]
    [InlineData(ActivityTelemetryLevel.Off)]
    [InlineData(ActivityTelemetryLevel.Summary)]
    [InlineData(ActivityTelemetryLevel.Errors)]
    [InlineData(ActivityTelemetryLevel.Span)]
    [InlineData(ActivityTelemetryLevel.SpanWithArguments)]
    public void TheReferencePageNamesEachLevelAsItsXamlExampleLoadsIt(ActivityTelemetryLevel level)
    {
        string page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "SetCaptureLevel.md"));
        Assert.Matches($@"(\*\*|`){level}\1", page);
        string xaml = Regex.Match(page, "```xml\\s+(.+?)```", RegexOptions.Singleline).Groups[1].Value;
        Assert.Contains("Level=\"Errors\"", xaml);
        var scope = Assert.IsType<SetCaptureLevel>(XamlServices.Parse(xaml.Replace("Level=\"Errors\"", $"Level=\"{level}\"")));
        Assert.Equal(level, scope.Level);
        Assert.Equal("Read all rows", scope.Body!.Handler.DisplayName);
    }

    [Fact]
    public async Task TheDesignerOffersEachLevelAndOneBody()
    {
        var scope = Scope(ActivityTelemetryLevel.Errors, Step("Inside"));
        Assert.Equal("Set Capture Level", scope.DisplayName);
        using var model = new SetCaptureLevelViewModel(new DesignServices());
        await model.InitializeAsync([
            new DisplayPropertyValue { Name = nameof(scope.Level), Value = scope.Level, IsVisible = true },
            new DisplayPropertyValue { Name = nameof(scope.Body), Value = scope.Body, IsVisible = true }
        ]);
        Assert.Same(scope.Body, model.Body.Value);
        Assert.Equal(ViewModelWidgetType.Container, model.Body.Widget.Type);
        Assert.True(model.Body.IsPrincipal && model.Level.IsPrincipal && model.Body.IsRequired);
        Assert.Equal(ActivityTelemetryLevel.Errors, model.Level.Value);
        Assert.Equal(ViewModelWidgetType.Dropdown, model.Level.Widget.Type);
        Assert.Equal(["Inherit", "Off", "Summary", "Errors", "Span", "Span+Arguments"], model.Level.DataSource.Items.Select(item => item.Label));
        foreach (var (name, tooltip) in new[] { ("Level", model.Level.Tooltip), ("Body", model.Body.Tooltip) })
            Assert.Equal(typeof(SetCaptureLevel).GetProperty(name)!.GetCustomAttribute<DescriptionAttribute>()!.Description, tooltip);
        model.Level.Value = ActivityTelemetryLevel.Off;
        Assert.Contains(nameof(scope.Level), (await model.AcceptChangesAsync()).ChangedPropertyNames);
    }

    /// <summary>Names in the flight recorder, in the order the activities ended.</summary>
    private static string[] Record(Activity root, RunConfiguration? settings = null)
    {
        var reports = new List<string>();
        var recorder = FlightRecorderExtension.CreateTestProfile(reports.Add);
        new WorkflowInvoker(root).UseSuperExtensions(root, [recorder], projectSettings: settings).Invoke(Limit);
        using var json = JsonDocument.Parse(Assert.Single(reports));
        return [.. json.RootElement.GetProperty("transitions"u8).EnumerateArray()
            .Where(step => step.GetProperty("state"u8).GetString() is ActivityStates.Closed or ActivityStates.Faulted)
            .Select(step => step.GetProperty("displayName"u8).GetString()!)
            .Where(name => name is not ("Sequence" or "Parallel" or "Main" or "Try" or "Invoke" or "Delay" or "Super Scope" or
                "Set Capture Level" or "Child") && !name.StartsWith("Literal") && !name.StartsWith("Variable"))];
    }

    private static RunConfiguration Rules(string json) =>
        new(inputs: new() { [SuperExtensionsSettingKeys.ActivityRules] = json });

    private static Sequence Workflow(params Activity[] steps)
    {
        var root = new Sequence { DisplayName = "Main" };
        foreach (var step in steps) root.Activities.Add(step);
        return root;
    }

    private static SetCaptureLevel Scope(ActivityTelemetryLevel level, params Activity[] steps)
    {
        var body = new Sequence();
        foreach (var step in steps) body.Activities.Add(step);
        return new() { Level = level, Body = new ActivityAction { Handler = body } };
    }

    private static Activity Step(string name) => new Done { DisplayName = name };

    private static Activity Wait() => new Delay { Duration = TimeSpan.FromMilliseconds(5) };

    private static Activity Fail(string name) => new Broken { DisplayName = name };

    private static TryCatch Catch(Activity body, Activity handler) => new()
    {
        DisplayName = "Try",
        Try = body,
        Catches = { new Catch<InvalidOperationException> { Action = new ActivityAction<InvalidOperationException> { Handler = handler } } }
    };

    private sealed class Done : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) { }
    }

    private sealed class Broken : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => throw new InvalidOperationException("Broken");
    }

    private sealed class Say(string text) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) =>
            context.GetExtension<IExecutorRuntime>().LogMessage(new LogMessage { Message = text });
    }

    private sealed class Invoke(Activity child) : NativeActivity
    {
        protected override void CacheMetadata(NativeActivityMetadata metadata) => metadata.AddChild(child);
        protected override void Execute(NativeActivityContext context) => context.ScheduleActivity(child);
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
