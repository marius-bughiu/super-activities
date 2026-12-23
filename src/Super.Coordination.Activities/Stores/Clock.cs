using System.Diagnostics;

namespace Super.Coordination.Activities;

/// <summary>Elapsed time and pauses. Tests replace it to reach deadlines without sleeping.</summary>
internal class Clock
{
    internal static readonly Clock System = new();
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();

    /// <summary>Ignores corrections of the wall clock. On Windows it also counts the time that the machine slept.</summary>
    internal virtual TimeSpan Now => _elapsed.Elapsed;

    internal virtual Task Delay(TimeSpan time, CancellationToken cancellation) => Task.Delay(time, cancellation);

    /// <summary>Waits for a task that may never end. False when the limit or a cancellation came first.</summary>
    internal async Task<bool> EndsWithin(Task task, TimeSpan limit, CancellationToken cancellation)
    {
        if (task.IsCompleted) return true;
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        await Task.WhenAny(task, Delay(limit, timer.Token)).ConfigureAwait(false);
        timer.Cancel();
        return task.IsCompleted;
    }
}

internal static class TaskExtensions
{
    /// <summary>Lets an abandoned call end without raising an unobserved exception.</summary>
    internal static void Forget(this Task task) => _ = task.ContinueWith(static done => _ = done.Exception,
        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
        TaskScheduler.Default);
}
