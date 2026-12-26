using System.Activities;

namespace Super.Banking.Activities;

/// <summary>Base of the activities that work on bank files. The work runs outside the workflow thread and stops when the workflow is canceled.</summary>
public abstract class BankingActivity : AsyncCodeActivity
{
    private protected BankingActivity() { }

    /// <summary>
    /// Reads the inputs on the workflow thread and returns the work. The work returns an action that sets the outputs.
    /// </summary>
    private protected abstract Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context);

    /// <inheritdoc />
    protected sealed override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        var work = Prepare(context);
        var cancel = new CancellationTokenSource();
        context.UserState = cancel;
        var done = new TaskCompletionSource<Action<AsyncCodeActivityContext>>(state, TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(() =>
        {
            try { done.SetResult(work(cancel.Token)); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { done.SetCanceled(cancel.Token); }
            catch (Exception error) { done.SetException(error); }
            callback(done.Task);
        });
        return done.Task;
    }

    /// <inheritdoc />
    protected sealed override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        var done = (Task<Action<AsyncCodeActivityContext>>)result;
        if (done.IsCanceled) context.MarkCanceled();
        else done.GetAwaiter().GetResult()(context);
    }

    /// <inheritdoc />
    protected sealed override void Cancel(AsyncCodeActivityContext context) => ((CancellationTokenSource)context.UserState).Cancel();
}

/// <summary>Checks that several activities share.</summary>
internal static class Input
{
    internal static string Path(InArgument<string> argument, ActivityContext context, string name)
    {
        var path = argument.Get(context);
        return string.IsNullOrWhiteSpace(path) ? throw new ArgumentException($"{name} is empty.", name) : path;
    }

    /// <summary>Returns null for an empty text, because an empty expression in Studio means that the input is not set.</summary>
    internal static string? Optional(InArgument<string> argument, ActivityContext context) =>
        argument.Get(context) is { Length: > 0 } text ? text : null;
}
