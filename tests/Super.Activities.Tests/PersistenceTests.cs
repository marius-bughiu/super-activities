using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using Super.TestFixtures;
using Xunit;

namespace Super.Activities.Tests;

public sealed class PersistenceTests
{
    // A scope holds a live exception and a running clock, which another process cannot restore.
    public static TheoryData<Activity> Scopes => new()
    {
        new RetryWithBackoff { Body = FailOnce() },
        new PollUntil<int>
        {
            Body = FailOnce(),
            Value = new Literal<int>(1),
            Condition = new Literal<bool>(true),
            NotReadyOn = "System.IO.IOException"
        }
    };

    [Theory]
    [MemberData(nameof(Scopes), DisableDiscoveryEnumeration = true)]
    public async Task HostCannotPersistTheWorkflowWhileTheScopeWaits(Activity scope)
    {
        var timers = new ManualTimers();
        var job = new Job(new Sequence { Activities = { scope, new Delay { Duration = TimeSpan.FromHours(1) } } }, timers);
        var persistable = new List<TimeSpan>();
        job.App.InstanceStore = new MemoryInstanceStore();
        // The host may save or unload the workflow at this event. Record which wait it belongs to.
        job.App.PersistableIdle = _ =>
        {
            persistable.Add(timers.Waits[^1]);
            return PersistableIdleAction.None;
        };
        Assert.Equal(ActivityInstanceState.Closed, (await job.RunToEnd(timers)).CompletionState);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromHours(1)], timers.Waits);
        Assert.Equal([TimeSpan.FromHours(1)], persistable);
    }

    // A Catch can wait for a person or another job. The host then saves the exception together with the workflow.
    [Fact]
    public async Task InvalidDataKeepsItsProblemsWhileACatchWaits()
    {
        DataValidationError[] errors = [new("in_Amount", null, "number", "The value must be a number."), new("Amount", 2, "required", "The value is missing.")];
        var (original, loaded) = await Reload(new DataValidationException("Two problems", errors));
        Assert.NotSame(original, loaded);
        Assert.Equal("Two problems", loaded.Message);
        Assert.Equal(errors, loaded.Errors);
    }

    [Fact]
    public async Task ATemplateErrorKeepsItsPlacesWhileACatchWaits()
    {
        TemplateError[] errors = [new("Templates/a.html", 2, 5, "The tag is empty."), new(null, 1, 1, "The tag is not closed.")];
        var (original, loaded) = await Reload(new TemplateException("Render Template File", errors));
        Assert.NotSame(original, loaded);
        Assert.Equal(original.Message, loaded.Message);
        Assert.Equal(errors, loaded.Errors);
    }

    private static async Task<(T Original, T Loaded)> Reload<T>(T original) where T : Exception
    {
        var caught = new DelegateInArgument<T>();
        var seen = new List<T>();
        Capture<T> Read() => new() { Value = caught, Keep = seen.Add };
        var workflow = new TryCatch
        {
            Try = new Step(() => throw original),
            Catches =
            {
                new Catch<T>
                {
                    Action = new() { Argument = caught, Handler = new Sequence { Activities = { Read(), new WaitForSignal(), Read() } } }
                }
            }
        };
        var store = new MemoryInstanceStore();
        var first = new Job(workflow);
        first.App.InstanceStore = store;
        await first.RunToIdle();
        first.App.Unload(Job.Limit);

        var second = new Job(workflow);
        second.App.InstanceStore = store;
        second.App.Load(first.App.Id, Job.Limit);
        second.Resume(new Bookmark(WaitForSignal.BookmarkName));
        Assert.Equal(ActivityInstanceState.Closed, (await second.Completed).CompletionState);
        Assert.Same(original, seen[0]);
        return (seen[0], seen[1]);
    }

    private static ActivityAction FailOnce()
    {
        var failed = false;
        return new()
        {
            Handler = new Step(() =>
            {
                if (failed) return;
                failed = true;
                throw new IOException();
            })
        };
    }
}
