using System.Activities;
using System.Activities.Presentation.ViewState;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using System.Data;
using System.Text.Json;
using Super.Activities;
using Super.Diagnostics.Activities;
using Super.Extensions;
using Xunit;

namespace Super.Testing.Activities.Tests;

public sealed class ActivityRunTests
{
    private const string Project =
        """{"dependencies":{"M.Super.Diagnostics.Activities":"[1.0.0]","M.Super.Testing.Activities":"[1.0.0]"}}""";

    private static Sequence Step(string name) => new() { DisplayName = name };

    private static string Record(Activity root, int transitions = 10_000, Dictionary<string, object>? settings = null)
    {
        using var job = new TestJob();
        foreach (var (key, value) in settings ?? []) job.Settings[key] = value;
        var reports = new List<string>();
        try { job.Run(root, extensions: FlightRecorderExtension.CreateTestProfile(reports.Add, transitions)); }
        catch (InvalidOperationException) { }
        return Assert.Single(reports);
    }

    private static (bool Passed, int Count, string Message) Check(string? json, string activity, ActivityRunCheck check = ActivityRunCheck.RanTimes,
        int times = 1, string? other = null, ActivityMatch by = ActivityMatch.DisplayName)
    {
        var outputs = WorkflowInvoker.Invoke(new CheckActivityRuns
        {
            Recording = new InArgument<string>(_ => json!), Activity = activity, Check = check, Times = times, OtherActivity = other!, MatchBy = by
        });
        return ((bool)outputs["Passed"], (int)outputs["RunCount"], (string)outputs["Message"]);
    }

    [Fact]
    public void ARecordedRunListsTheActivitiesInOrder()
    {
        var count = new Variable<int>("count", 0);
        var json = Record(new Sequence
        {
            DisplayName = "Main",
            Variables = { count },
            Activities =
            {
                Step("Read order"),
                new While(context => count.Get(context) < 3)
                {
                    DisplayName = "Lines",
                    Body = new Sequence
                    {
                        DisplayName = "Line",
                        Activities = { new Assign<int> { DisplayName = "Next", To = count, Value = new InArgument<int>(context => count.Get(context) + 1) } }
                    }
                },
                new If(_ => false) { DisplayName = "Large?", Then = Step("Ask manager") },
                new Throw { DisplayName = "Stop", Exception = new InArgument<Exception>(_ => new InvalidOperationException()) },
                Step("Archive")
            }
        });
        var recording = ActivityRecording.Parse(json);
        Assert.True(recording.IsComplete);
        Assert.Equal(["Main", "Read order", "Lines", "Line", "Next", "Line", "Next", "Line", "Next", "Large?", "Stop"],
            recording.Runs.Select(run => run.DisplayName).Where(name => char.IsUpper(name[0]) && !name.Contains('<') && !name.StartsWith("Lambda") && !name.StartsWith("Literal")));
        Assert.Equal(recording.Runs.Count, recording.Runs.Select(run => run.InstanceId).Distinct().Count());
        var step = recording.Runs.Single(run => run.DisplayName == "Read order");
        Assert.Equal(("Closed", "System.Activities.Statements.Sequence", null), (step.State, step.ActivityType, step.IdRef));
        Assert.NotNull(step.Duration);
        Assert.True(step.FirstSeen > DateTime.UtcNow.AddMinutes(-1));
        Assert.Equal("Faulted", recording.Runs.Single(run => run.DisplayName == "Stop").State);

        Assert.Equal((true, 3, "'Next' ran 3 times. Expected: 3 times."), Check(json, "Next", times: 3));
        Assert.Equal((false, 3, "'Next' ran 3 times. Expected: once."), Check(json, "Next"));
        Assert.Equal((false, 0, "'next' ran 0 times. Expected: once."), Check(json, "next"));
        Assert.Equal((true, 0, "'Ask manager' ran 0 times. Expected: never."), Check(json, "Ask manager", ActivityRunCheck.NeverRan));
        Assert.False(Check(json, "Next", ActivityRunCheck.NeverRan).Passed);
        Assert.Equal((true, 1, "'Read order' ran once and 'Next' ran 3 times. 'Read order' did start first. Expected: before 'Next'."),
            Check(json, "Read order", ActivityRunCheck.RanBefore, other: "Next"));
        Assert.Contains("did not start first", Check(json, "Next", ActivityRunCheck.RanBefore, other: "Read order").Message);
        // An activity that did not run is never before or after another one.
        Assert.False(Check(json, "Read order", ActivityRunCheck.RanBefore, other: "Archive").Passed);
        Assert.False(Check(json, "Archive", ActivityRunCheck.RanBefore, other: "Read order").Passed);
        Assert.False(Check(json, "Next", ActivityRunCheck.RanBefore, other: "Next").Passed);
    }

    [Fact]
    public void AnIncompleteRecordingNeverPasses()
    {
        string cut = Record(new Sequence { Activities = { Step("First"), Step("Second"), Step("Third") } }, transitions: 3);
        var recording = ActivityRecording.Parse(cut);
        Assert.False(recording.IsComplete);
        Assert.True(recording.Dropped > 0);
        foreach (var check in new[] { ActivityRunCheck.NeverRan, ActivityRunCheck.RanTimes })
        {
            var result = Check(cut, "First", check, times: 0);
            Assert.Equal((false, 0), (result.Passed, result.Count));
            Assert.Contains($"lost {recording.Dropped} transitions", result.Message);
        }
        string hidden = Record(new Sequence { Activities = { Step("First") } }, settings: new()
        {
            [SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"First","level":"Off"}]"""
        });
        Assert.False(Check(hidden, "First", ActivityRunCheck.NeverRan).Passed);
    }

    /// <summary>Runs steps in a project that has the recorder's package, as a Robot does. Then checks the recording.</summary>
    private static (bool Passed, int Count, string Message) RunProject(TestJob job, string activity, ActivityRunCheck check,
        params Activity[] steps)
    {
        SuperExtensions.Clear();
        Assert.NotNull(typeof(FlightRecorderExtension));
        File.WriteAllText(Path.Combine(job.Project.FullName, "project.json"), Project);
        var (json, passed, count, message) = (new Variable<string>(), new Variable<bool>(), new Variable<int>(), new Variable<string>());
        var results = new List<(bool, int, string)>();
        var root = new Sequence { Variables = { json, passed, count, message } };
        foreach (var step in steps) root.Activities.Add(step);
        root.Activities.Add(new GetFlightRecorder { Json = json });
        root.Activities.Add(new CheckActivityRuns
        {
            Recording = json, Activity = activity, Check = check, OtherActivity = "Other", Passed = passed, RunCount = count, Message = message
        });
        root.Activities.Add(Keep(results, context => ValueTuple.Create(passed.Get(context), count.Get(context), message.Get(context))));
        job.Run(root);
        return Assert.Single(results);
    }

    private static AddToCollection<T> Keep<T>(List<T> target, System.Linq.Expressions.Expression<Func<ActivityContext, T>> value) =>
        new() { Collection = new InArgument<ICollection<T>>(_ => target), Item = new InArgument<T>(value) };

    private sealed class Act(Action<CodeActivityContext> action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action(context);
    }

    [Theory]
    [InlineData("Notify ops@example.com")]
    [InlineData("Pay 4111 1111 1111 1111")]
    [InlineData("Open https://user:pw@example.com/")]
    public void ANameThatTheRecorderRedactsNeverPasses(string name)
    {
        using var job = new TestJob(testProfile: true);
        foreach (var check in Enum.GetValues<ActivityRunCheck>())
        {
            var result = RunProject(job, name, check, new SuperInitialize(), Step(name), Step("Other"));
            Assert.Equal((false, 0), (result.Passed, result.Count));
            Assert.Contains("redaction rules", result.Message);
            Assert.DoesNotContain(name, result.Message);
        }
        // The other name of Ran before counts too, and an ordinary name still works.
        Assert.Contains("redaction rules", Check(Record(Step("Other")), "Other", ActivityRunCheck.RanBefore, other: name).Message);
        Assert.True(RunProject(job, "Send order", ActivityRunCheck.RanBefore, new SuperInitialize(), Step("Send order"), Step("Other")).Passed);
        Assert.False(RunProject(job, "Send order", ActivityRunCheck.NeverRan, new SuperInitialize(), Step("Send order")).Passed);
    }

    [Fact]
    public void ANameWithAResolvedAssetValueNeverPasses()
    {
        using var job = new TestJob(testProfile: true);
        var resolve = new Act(context =>
        {
            var settings = (RunConfiguration)SuperExtensions.SettingsForRun(context);
            settings.Protect("synthetic-asset");
        });
        var result = RunProject(job, "Open synthetic-asset", ActivityRunCheck.NeverRan, resolve, new SuperInitialize(), Step("Open synthetic-asset"));
        Assert.False(result.Passed);
        Assert.Contains("redaction rules", result.Message);
    }

    [Fact]
    public void AnAutomaticAttachmentHidesTheValuesOfItsOwnSettings()
    {
        // The recorder reads its settings apart from those of the activities.
        using var job = new TestJob(testProfile: true);
        job.Settings[SuperExtensionsSettingKeys.AutomaticAttach] = "Always";
        var resolve = new Act(context => SuperExtensions.StateFor(context).Binding!.Protect("synthetic-asset"));
        Assert.True(RunProject(job, "Skipped", ActivityRunCheck.NeverRan, Step("Send order")).Passed);
        var result = RunProject(job, "Open synthetic-asset", ActivityRunCheck.NeverRan, resolve, Step("Open synthetic-asset"));
        Assert.Equal((false, 0), (result.Passed, result.Count));
        Assert.Contains("redaction rules", result.Message);
    }

    [Fact]
    public void TheRunSummaryAgreesWithTheRecording()
    {
        SuperExtensions.Clear();
        using var job = new TestJob(testProfile: true);
        File.WriteAllText(Path.Combine(job.Project.FullName, "project.json"), Project);
        var (summary, recording) = (new Variable<string>(), new Variable<string>());
        var results = new List<(string Summary, string Recording)>();
        var attempt = new SuperScope { DisplayName = "Attempt", Activities = { new InjectFault { Times = 2 }, Step("Send order") } };
        job.Run(new Sequence
        {
            Variables = { summary, recording },
            Activities =
            {
                new SuperInitialize(),
                new RetryWithBackoff { MaxAttempts = 3, InitialDelay = TimeSpan.FromMilliseconds(1), Body = new() { Handler = attempt } },
                TestJob.Catch(new Throw
                {
                    DisplayName = "Broken input", Exception = new InArgument<Exception>(_ => MissingInput())
                }, []),
                new GetRunSummary { Json = summary },
                new GetFlightRecorder { Json = recording },
                Keep(results, context => ValueTuple.Create(summary.Get(context), recording.Get(context)))
            }
        });
        var (counted, text) = Assert.Single(results);
        using var json = JsonDocument.Parse(counted);
        var counts = json.RootElement.GetProperty("activities");
        int Number(string name) => counts.GetProperty(name).GetInt32();
        var recorded = ActivityRecording.Parse(text);
        Assert.True(recorded.IsComplete);
        Assert.False(json.RootElement.GetProperty("gaps").GetBoolean());
        Assert.Equal(3, recorded.CountRuns("Attempt"));
        Assert.Equal(Number("retried"), recorded.CountRuns("Attempt") - 1);
        // The step failed before its body. The recording has it as a failed run and the summary as one that never started.
        Assert.Equal("Faulted", Assert.Single(recorded.Runs, run => run.DisplayName == "Broken input").State);
        Assert.Equal(1, Number("notStarted"));
        Assert.Equal(Number("faulted") + 1, recorded.Runs.Count(run => run.State == "Faulted"));
        // The recording was read after the summary. It also has the step that read the summary.
        Assert.Equal(1, recorded.CountRuns("Get Run Summary"));
    }

    private static Exception MissingInput() => throw new InvalidOperationException("synthetic");

    [Theory]
    [InlineData(ActivityRunCheck.NeverRan)]
    [InlineData(ActivityRunCheck.RanTimes)]
    public void StepsBeforeALateSuperInitializeMakeTheRecordingIncomplete(ActivityRunCheck check)
    {
        Activity[] steps = [new Sequence { DisplayName = "Early" }, new SuperInitialize()];
        using var job = new TestJob(testProfile: true);
        // A few steps wait in the buffer and arrive.
        Assert.Equal((check == ActivityRunCheck.RanTimes, 1), RunProject(job, "Early", check, steps) is var few ? (few.Passed, few.Count) : default);

        var many = Enumerable.Range(0, 130).Select(_ => Step("Early"));
        var result = RunProject(job, "Delete orders", check, [.. many, Step("Delete orders"), new SuperInitialize()]);
        Assert.Equal((false, 0), (result.Passed, result.Count));
        // The buffer keeps the first 256 records of the workflow.
        Assert.Matches("lost [1-9][0-9]* transitions. Put Super Initialize first", result.Message);
        Assert.Contains(job.Warnings, warning => warning.Contains("SUPER-D010"));
    }

    [Fact]
    public void AnOrdinaryRecorderNeverPasses()
    {
        using var job = new TestJob();
        job.Settings["Super.Diagnostics.FlightRecorder.Enabled"] = "true";
        job.Settings[SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"Delete orders","level":"Off"}]""";
        foreach (string name in new[] { "Delete orders", "Shown" })
        {
            var result = RunProject(job, name, ActivityRunCheck.NeverRan, new SuperInitialize(), Step("Delete orders"));
            Assert.Equal((false, 0), (result.Passed, result.Count));
            Assert.Contains("Turn on the test profile", result.Message);
        }
    }

    [Fact]
    public void ARecordingThatStartsInTheMiddleNeverPasses()
    {
        // The first attempt fails, so the framework ignores the step between the two.
        using var job = new TestJob(testProfile: true);
        job.Settings[SuperExtensionsSettingKeys.RedactionPolicy] = "{";
        var result = RunProject(job, "Delete orders", ActivityRunCheck.NeverRan, new SuperInitialize(), Step("Delete orders"),
            new Act(_ => job.Settings.Remove(SuperExtensionsSettingKeys.RedactionPolicy)), new SuperInitialize(), Step("Last"));
        Assert.Equal((false, 0), (result.Passed, result.Count));
        Assert.Contains("lost", result.Message);

        // A self-hosted run gets a new recording when the first activity reads the settings of the Robot.
        using var host = new TestJob();
        var json = new Variable<string>();
        var recordings = new List<string>();
        host.Run(new Sequence
        {
            Variables = { json },
            Activities =
            {
                Step("Delete orders"), new Act(context => SuperExtensions.SettingsForRun(context)), Step("Last"),
                new GetFlightRecorder { Json = json }, Keep(recordings, context => json.Get(context))
            }
        }, extensions: FlightRecorderExtension.CreateTestProfile(_ => { }));
        string recording = Assert.Single(recordings);
        result = Check(recording, "Delete orders", ActivityRunCheck.NeverRan);
        Assert.Equal((false, 0), (result.Passed, result.Count));
        Assert.Contains("may not have the whole run", result.Message);
        Assert.Equal(1, Check(recording, "Last").Count);
    }

    [Fact]
    public void TheActivitiesOfTheRecorderAreInATestRecording()
    {
        string json = Record(new Sequence { Activities = { new GetFlightRecorder(), new SaveFailureSnapshot(), new GetRunSummary() } });
        Assert.True(Check(json, "Save Failure Snapshot").Passed);
        Assert.True(Check(json, "Get Flight Recorder").Passed);
        Assert.True(Check(json, "Get Run Summary").Passed);
    }

    [Fact]
    public void CodeCanUseATestRecording()
    {
        string json = "";
        using (var run = CodedRun.Begin("Main", extensions: [FlightRecorderExtension.CreateTestProfile(text => json = text)]))
        {
            run.Step("Work", () => { });
            run.Complete();
        }
        Assert.True(Check(json, "Work").Passed);
        Assert.True(Check(json, "Skipped", ActivityRunCheck.NeverRan).Passed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NoRecordingNeverPasses(string? json) =>
        Assert.Contains("There is no recording", Check(json, "First", ActivityRunCheck.NeverRan) is { Passed: false } result ? result.Message : "");

    [Fact]
    public void DesignerIdsWorkWhenTheHostKeepsThem()
    {
        // The loader drops the ID while the assembly that defines it is not loaded.
        Assert.Null(WorkflowViewState.GetIdRef(new Sequence()));
        using var xaml = new StringReader("""
            <Sequence xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                xmlns:sap2010="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation"
                mc:Ignorable="sap2010" sap2010:WorkflowViewState.IdRef="Sequence_4">
              <Sequence DisplayName="Same name" sap2010:WorkflowViewState.IdRef="Sequence_1"/>
              <Sequence DisplayName="Same name" sap2010:WorkflowViewState.IdRef="Sequence_2"/>
            </Sequence>
            """);
        string json = Record(ActivityXamlServices.Load(xaml));
        Assert.Equal(2, Check(json, "Same name").Count);
        Assert.True(Check(json, "Sequence_2", by: ActivityMatch.IdRef).Passed);
        Assert.True(Check(json, "Sequence_1", ActivityRunCheck.RanBefore, other: "Sequence_2", by: ActivityMatch.IdRef).Passed);
        Assert.True(Check(json, "Sequence_3", ActivityRunCheck.NeverRan, by: ActivityMatch.IdRef).Passed);

        var result = Check(Record(new Sequence { Activities = { Step("First") } }), "Sequence_1", ActivityRunCheck.NeverRan, by: ActivityMatch.IdRef);
        Assert.False(result.Passed);
        Assert.Contains("no designer IDs", result.Message);
    }

    [Theory]
    [InlineData(ActivityRunCheck.NeverRan)]
    [InlineData(ActivityRunCheck.RanTimes)]
    public void AStepWithoutADesignerIdCanBeTheMissingOne(ActivityRunCheck check)
    {
        var (number, known) = (new Variable<int>("number"), Step("Known"));
        var main = new Sequence { Variables = { number }, Activities = { known, new Assign<int> { To = number, Value = 1 } } };
        WorkflowViewState.SetIdRef(main, "Sequence_1");
        WorkflowViewState.SetIdRef(known, "Sequence_2");
        string json = Record(main);
        Assert.True(ActivityRecording.Parse(json).IsComplete);

        // The Assign has no ID, so it can be any Assign.
        foreach (string id in new[] { "Assign`1_1", "Assign_1" })
        {
            var result = Check(json, id, check, times: 0, by: ActivityMatch.IdRef);
            Assert.Equal((false, 0, $"The recording does not have '{id}', but 1 of its runs could be this step. They have no designer ID. Match by display name instead."), result);
        }
        // A text that is no ID of Studio never passes either.
        Assert.False(Check(json, "Known", check, times: 0, by: ActivityMatch.IdRef).Passed);
        // Steps of other types do not matter. An ID that is in the recording counts as before.
        Assert.True(Check(json, "Sequence_3", check, times: 0, by: ActivityMatch.IdRef).Passed);
        Assert.True(Check(json, "Sequence_2", by: ActivityMatch.IdRef).Passed);
        Assert.True(Check(json, "Assign_1", check, times: 0).Passed);
    }

    [Fact]
    public void AWorkflowChecksItsOwnRunSoFar()
    {
        var (json, passed) = (new Variable<string>("json"), new Variable<bool>("passed"));
        var results = new List<bool>();
        using var job = new TestJob();
        job.Run(new Sequence
        {
            Variables = { json, passed },
            Activities =
            {
                Step("Work"), new GetFlightRecorder { Json = json },
                new CheckActivityRuns { Recording = json, Activity = "Work", Passed = passed },
                new AddToCollection<bool> { Collection = new InArgument<ICollection<bool>>(_ => results), Item = passed }
            }
        }, extensions: FlightRecorderExtension.CreateTestProfile(_ => { }));
        Assert.True(Assert.Single(results));
    }

    public static TheoryData<Activity> EveryActivity => new()
    {
        new DiffDataTables { Expected = new InArgument<DataTable>(_ => new DataTable()), Actual = new InArgument<DataTable>(_ => new DataTable()) },
        new VerifySnapshot { Actual = new InArgument<object>(_ => "text"), SnapshotName = "a.txt" },
        new SuperScope { Activities = { new InjectFault() } },
        new CheckActivityRuns { Recording = "", Activity = "Send order" }
    };

    [Theory, MemberData(nameof(EveryActivity), DisableDiscoveryEnumeration = true)]
    public void EachActivityLetsASeparateWorkflowAttach(Activity activity)
    {
        using var job = new TestJob();
        job.Settings[SuperExtensionsSettingKeys.AutomaticAttach] = "Always";
        job.Run(new Sequence { Activities = { activity } });
        Assert.Single(job.Messages, message => message.Contains("binding=automatic status=Attached"));
    }

    [Theory]
    [InlineData("not json Ada")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"type":"other","schemaVersion":"1.0.0","transitions":[],"dropped":0}""")]
    [InlineData("""{"type":"io.github.marius_bughiu.super.diagnostics.flight","schemaVersion":"2.0.0","transitions":[],"dropped":0}""")]
    [InlineData("""{"type":"io.github.marius_bughiu.super.diagnostics.flight","schemaVersion":"1.0.0","transitions":["Ada"],"dropped":0}""")]
    [InlineData("""{"type":"io.github.marius_bughiu.super.diagnostics.flight","schemaVersion":"1.0.0","transitions":[],"dropped":"x"}""")]
    public void OtherTextIsAnErrorWithoutItsContent(string json)
    {
        var error = Assert.Throws<ArgumentException>(() => ActivityRecording.Parse(json));
        Assert.Contains("Get Flight Recorder", error.Message);
        Assert.DoesNotContain("Ada", error.ToString());
    }

    [Fact]
    public void WrongInputsAreErrors()
    {
        string json = Record(new Sequence());
        Assert.Throws<ArgumentOutOfRangeException>(() => Check(json, "A", times: -1));
        Assert.Throws<ArgumentException>(() => Check(json, ""));
        Assert.Throws<ArgumentException>(() => Check(json, new string('a', 257)));
        Assert.Throws<ArgumentException>(() => Check(json, new string('a', 129), by: ActivityMatch.IdRef));
        Assert.Throws<ArgumentException>(() => Check(json, "A", ActivityRunCheck.RanBefore));
        Assert.Throws<ArgumentOutOfRangeException>(() => Check(json, "A", (ActivityRunCheck)9));
        Assert.Throws<ArgumentOutOfRangeException>(() => Check(json, "A", by: (ActivityMatch)9));
        Assert.Throws<ArgumentNullException>(() => ActivityRecording.Parse(null!));
    }
}
