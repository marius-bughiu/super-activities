using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using Super.TestFixtures;
using Xunit;

namespace Super.Activities.Tests;

/// <summary>A scope holds a live exception and a running clock, which another process cannot restore.</summary>
public sealed class PersistenceTests
{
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
