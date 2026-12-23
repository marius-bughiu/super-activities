using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Data;
using Super.TestFixtures;
using Xunit;

namespace Super.Calendar.Activities.Tests;

/// <summary>Runs each activity in the workflow engine.</summary>
public sealed class ActivityTests
{
    private const string Berlin = "Europe/Berlin", Office = "Mon-Fri 09:00-17:00";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly BusinessCalendar Christmas = new(Berlin, Office, [new(2026, 12, 25)]);

    [Fact]
    public void EveryActivityUsesTheSharedCalendar()
    {
        var eve = new DateTime(2026, 12, 24);
        Assert.Equal(false, Result(new IsBusinessDay { Date = new(eve.AddDays(1)) }));
        Assert.Equal(new DateTime(2026, 12, 30), Result(new AddBusinessDays { Date = new(eve), Days = 3 }));
        Assert.Equal(3, Result(new CountBusinessDays { StartDate = new(eve), EndDate = new(new DateTime(2026, 12, 30)) }));
        Assert.Equal(new DateTime(2026, 12, 28), Result(new GetNextBusinessDay { Date = new(eve) }));
        Assert.Equal(eve, Result(new GetNextBusinessDay { Date = new(eve), IncludeDate = true }));
        Assert.Equal(true, Result(new IsWithinBusinessHours { Time = new(eve.AddHours(9)) }));
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 15, 0, 0, TimeSpan.FromHours(1)),
            Result(new CalculateSlaDeadline { Start = new(eve.AddHours(15)), Duration = new(TimeSpan.FromHours(8)) }));
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.FromHours(1)),
            Result(new GetNextCronOccurrence { Expression = "0 8 * * *", After = new(eve.AddHours(9)) }));
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.FromHours(1)),
            Result(new GetNextCronOccurrence { Expression = "0 8 * * *", After = new(eve.AddHours(9)), BusinessDaysOnly = true }));
    }

    [Fact]
    public void RemovedOptionalPropertiesDoNotFailTheRun()
    {
        var eve = new DateTime(2026, 12, 24);
        var inputs = new Dictionary<string, object> { ["Calendar"] = Christmas };
        foreach (var activity in new Activity[]
        {
            new IsBusinessDay { Date = new(eve), Result = null },
            new AddBusinessDays { Date = new(eve), Days = 1, Result = null },
            new CountBusinessDays { StartDate = new(eve), EndDate = new(eve), Result = null },
            new GetNextBusinessDay { Date = new(eve), IncludeDate = null, Result = null },
            new IsWithinBusinessHours { Time = new(eve), Result = null },
            new CalculateSlaDeadline { Start = new(eve), Duration = new(TimeSpan.Zero), Result = null },
            new GetNextCronOccurrence { Expression = "@daily", After = new(eve), BusinessDaysOnly = null, Result = null }
        })
            WorkflowInvoker.Invoke(activity, inputs, Timeout);
        WorkflowInvoker.Invoke(new CreateBusinessCalendar
        {
            TimeZone = Berlin, BusinessHours = Office, HolidayFile = null, HolidayTable = null, HolidayText = null,
            HolidayDates = null, HolidayColumn = null, DateFormat = null, Calendar = null
        }, Timeout);
    }

    [Fact]
    public void AnEmptyCalendarVariablePointsToTheMissingStep()
    {
        foreach (var activity in new Activity[]
        {
            new IsBusinessDay { Calendar = Empty<BusinessCalendar>(), Date = new(new DateTime(2026, 12, 24)) },
            new CalculateSlaDeadline { Calendar = Empty<BusinessCalendar>(), Start = new(new DateTime(2026, 12, 24)), Duration = new(TimeSpan.Zero) }
        })
            Assert.StartsWith("The calendar is empty. Run Create Business Calendar first",
                Assert.Throws<InvalidOperationException>(() => WorkflowInvoker.Invoke(activity, Timeout)).Message);
    }

    [Fact]
    public void HolidaysOfAllSourcesAddUp()
    {
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "Tag;Name\n24.12.2026;Heiligabend");
            var table = new DataTable { Columns = { { "Tag", typeof(string) } } };
            table.Rows.Add("25.12.2026");
            var calendar = Create(new()
            {
                HolidayFile = file,
                HolidayTable = new(_ => table),
                HolidayText = "BEGIN:VCALENDAR\nBEGIN:VEVENT\nDTSTART:20261228\nEND:VEVENT\nEND:VCALENDAR",
                HolidayDates = new(_ => new List<DateTime> { new(2026, 12, 29), new(2026, 12, 25) }),
                HolidayColumn = "Tag",
                DateFormat = "dd.MM.yyyy"
            });
            Assert.Equal([new(2026, 12, 24), new(2026, 12, 25), new(2026, 12, 28), new(2026, 12, 29)], calendar.Holidays);
            Assert.Equal(new(2026, 12, 30), calendar.GetNextBusinessDay(new(2026, 12, 23)));
            Assert.Equal((Berlin, Office), (calendar.TimeZone, calendar.BusinessHours));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void HolidaysAreOptionalAndCollectionsMayBeEmpty()
    {
        Assert.Empty(Create(new()).Holidays);
        Assert.Empty(Create(new() { HolidayTable = new(_ => new DataTable()), HolidayDates = new(_ => Array.Empty<DateTime>()) }).Holidays);
    }

    // A failed download leaves an empty variable. The calendar must not lose those holidays silently.
    [Fact]
    public void ASourceThatIsSetButEmptyIsAnError()
    {
        foreach (var (activity, label) in new (CreateBusinessCalendar, string)[]
        {
            (new() { HolidayFile = Empty<string>() }, "Holiday file"),
            (new() { HolidayText = Empty<string>() }, "Holiday text"),
            (new() { HolidayText = "" }, "Holiday text"),
            (new() { HolidayTable = Empty<DataTable>() }, "Holiday table"),
            (new() { HolidayDates = Empty<IEnumerable<DateTime>>() }, "Holiday dates")
        })
            Assert.StartsWith($"{label} is set but its value is empty.",
                Assert.Throws<InvalidOperationException>(() => Create(activity)).Message);
    }

    [Fact]
    public void AWrongZoneOrSourceFailsTheActivityWithoutACalendar()
    {
        Assert.StartsWith("Time zone 'Mars/Olympus' was not found.", Assert.Throws<ArgumentException>(
            () => WorkflowInvoker.Invoke(new CreateBusinessCalendar { TimeZone = "Mars/Olympus", BusinessHours = Office }, Timeout)).Message);
        Assert.Throws<ArgumentException>(() => Create(new() { HolidayText = "Date\n2026-12-25\nunknown" }));
        Assert.Throws<FileNotFoundException>(() => Create(new() { HolidayFile = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()) }));
    }

    [Fact]
    public async Task ACalendarVariableSurvivesPersistence()
    {
        var store = new MemoryInstanceStore();
        var first = new WorkflowApplication(WaitAndCalculate()) { InstanceStore = store };
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Idle = _ => idle.TrySetResult();
        first.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        first.Unload(Timeout);

        // The second host gets nothing but the saved bytes.
        var second = new WorkflowApplication(WaitAndCalculate()) { InstanceStore = store };
        var completed = new TaskCompletionSource<IDictionary<string, object>>(TaskCreationOptions.RunContinuationsAsynchronously);
        second.Completed = result => completed.TrySetResult(result.Outputs);
        second.Aborted = result => completed.TrySetException(result.Reason);
        second.Load(first.Id, Timeout);
        Assert.Equal(BookmarkResumptionResult.Success, second.ResumeBookmark("continue", null, Timeout));
        var outputs = await completed.Task.WaitAsync(Timeout);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 15, 0, 0, TimeSpan.FromHours(1)), outputs["Deadline"]);
    }

    private static DynamicActivity WaitAndCalculate()
    {
        var calendar = new Variable<BusinessCalendar>("calendar");
        return new()
        {
            Properties = { new() { Name = "Deadline", Type = typeof(OutArgument<DateTimeOffset>) } },
            Implementation = () => new Sequence
            {
                Variables = { calendar },
                Activities =
                {
                    new CreateBusinessCalendar
                    {
                        TimeZone = "W. Europe Standard Time", BusinessHours = Office,
                        HolidayText = "Date\n2026-12-25", Calendar = calendar
                    },
                    new Pause(),
                    new CalculateSlaDeadline
                    {
                        Calendar = calendar, Start = new(new DateTime(2026, 12, 24, 15, 0, 0)),
                        Duration = new(TimeSpan.FromHours(8)),
                        Result = new(new ArgumentReference<DateTimeOffset>("Deadline"))
                    }
                }
            }
        };
    }

    private sealed class Pause : NativeActivity
    {
        protected override bool CanInduceIdle => true;
        protected override void Execute(NativeActivityContext context) => context.CreateBookmark("continue");
    }

    // The expression is set, but the variable never got a value.
    private static InArgument<T> Empty<T>() where T : class => new(_ => null!);

    private static BusinessCalendar Create(CreateBusinessCalendar activity)
    {
        activity.TimeZone = Berlin;
        activity.BusinessHours = Office;
        return Assert.IsType<BusinessCalendar>(WorkflowInvoker.Invoke(activity, Timeout)["Calendar"]);
    }

    private static object Result(Activity activity) =>
        WorkflowInvoker.Invoke(activity, new Dictionary<string, object> { ["Calendar"] = Christmas }, Timeout)["Result"];
}
