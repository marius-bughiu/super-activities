using System.Activities;

namespace Super.Coordination.Activities;

/// <summary>Runs asynchronous work away from the workflow thread. The work reports its result by itself.</summary>
internal sealed class AsyncStep : AsyncCodeActivity
{
    public InArgument<Func<CancellationToken, Task>> Work { get; set; } = new();

    /// <summary>A delegate takes its argument when it is scheduled, so each step can have its own work.</summary>
    internal static ActivityAction<Func<CancellationToken, Task>> Create()
    {
        var work = new DelegateInArgument<Func<CancellationToken, Task>>();
        return new() { Argument = work, Handler = new AsyncStep { Work = work } };
    }

    protected override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        var cancel = new CancellationTokenSource();
        context.UserState = cancel;
        var work = Work.Get(context);
        var done = new TaskCompletionSource(state, TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try
            {
                await work(cancel.Token).ConfigureAwait(false);
                done.SetResult();
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { done.SetCanceled(cancel.Token); }
            catch (Exception ex) { done.SetException(ex); }
            callback(done.Task);
        });
        return done.Task;
    }

    protected override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        var done = (Task)result;
        if (done.IsCanceled) context.MarkCanceled();
        else done.GetAwaiter().GetResult();
    }

    protected override void Cancel(AsyncCodeActivityContext context) => ((CancellationTokenSource)context.UserState).Cancel();
}
