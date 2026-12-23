using System.Activities;
using System.Activities.Statements;
using Xunit;

namespace Super.Activities.Tests;

/// <summary>Hosts one workflow run. Pass timers to run its delays and clock without waiting.</summary>
internal sealed class Job
{
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<WorkflowApplicationCompletedEventArgs> _completed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<WorkflowApplicationCompletedEventArgs> Completed => _completed.Task.WaitAsync(Limit);
    internal WorkflowApplication App { get; }

    internal Job(Activity workflow, ManualTimers? timers = null, IDictionary<string, object>? inputs = null,
        params object[] extensions)
    {
        // A host cannot load a saved workflow if it was created with inputs, even without any entry.
        App = inputs is null ? new(workflow) : new(workflow, inputs);
        App.Idle = _ => _idle.TrySetResult();
        App.Completed = e =>
        {
            _idle.TrySetException(e.TerminationException ?? new InvalidOperationException("Job ended before idle."));
            _completed.TrySetResult(e);
        };
        App.OnUnhandledException = _ => UnhandledExceptionAction.Terminate;
        App.Aborted = e =>
        {
            _idle.TrySetException(e.Reason);
            _completed.TrySetException(e.Reason);
        };
        foreach (var extension in extensions) App.Extensions.Add(extension);
        if (timers is null) return;
        App.Extensions.Add(timers);
        App.Extensions.Add(timers.Clock);
    }

    internal void Resume(Bookmark bookmark) =>
        Assert.Equal(BookmarkResumptionResult.Success, App.ResumeBookmark(bookmark, null, Limit));

    internal async Task RunToIdle(Bookmark? bookmark = null)
    {
        Continue(bookmark);
        await _idle.Task.WaitAsync(Limit);
    }

    // Fires the workflow's timers in order of their due time until it ends.
    internal async Task<WorkflowApplicationCompletedEventArgs> RunToEnd(ManualTimers timers)
    {
        Continue();
        for (var fired = 0; ; fired++)
        {
            await Task.WhenAny(_idle.Task).WaitAsync(Limit);
            if (_idle.Task.IsFaulted) return await Completed;
            Assert.True(fired < 1000, "The workflow keeps starting timers.");
            Continue(timers.Next());
        }
    }

    private void Continue(Bookmark? bookmark = null)
    {
        if (bookmark is null) App.Run(Limit);
        else
        {
            _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Resume(bookmark);
        }
    }
}

/// <summary>Holds workflow delays until a test fires them.</summary>
internal sealed class ManualTimers : TimerExtension
{
    private readonly List<(TimeSpan Due, TimeSpan Duration, Bookmark Bookmark)> _pending = [];
    internal ManualClock Clock { get; } = new();
    // Fires every timer this much after its due time, or before it if negative.
    internal TimeSpan Late { get; set; }
    internal List<TimeSpan> Waits { get; } = [];
    internal List<Bookmark> Canceled { get; } = [];

    internal Bookmark this[TimeSpan duration] => _pending.Single(timer => timer.Duration == duration).Bookmark;

    // Takes the earliest timer and moves the clock to it.
    internal Bookmark Next()
    {
        var timer = _pending.MinBy(timer => timer.Due);
        _pending.Remove(timer);
        var due = timer.Due + Late;
        if (due > Clock.Now) Clock.Advance(due - Clock.Now);
        return timer.Bookmark;
    }

    protected override void OnRegisterTimer(TimeSpan timeout, Bookmark bookmark)
    {
        Waits.Add(timeout);
        _pending.Add((Clock.Now + timeout, timeout, bookmark));
    }

    protected override void OnCancelTimer(Bookmark bookmark)
    {
        Canceled.Add(bookmark);
        _pending.RemoveAll(timer => timer.Bookmark.Equals(bookmark));
    }
}

internal sealed class ManualClock : MonotonicClock
{
    // A scope must measure from its own start, so begin at an arbitrary time.
    private TimeSpan _now = TimeSpan.FromDays(3);
    internal override TimeSpan Now => _now;
    internal void Advance(TimeSpan duration) => _now += duration;
}

internal sealed class Step(Action action) : CodeActivity
{
    protected override void Execute(CodeActivityContext context) => action();
}

internal sealed class Read<T>(Func<T> read) : CodeActivity<T>
{
    protected override T Execute(CodeActivityContext context) => read();
}
