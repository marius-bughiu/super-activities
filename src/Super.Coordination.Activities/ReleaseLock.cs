using System.Activities;
using System.ComponentModel;

namespace Super.Coordination.Activities;

/// <summary>
/// Releases a lock from Acquire Lock. Use it in a Finally block. It does nothing when the handle is empty,
/// so a failed Acquire Lock keeps its own error.
/// </summary>
[DisplayName(Name)]
[Description("Releases a lock from Acquire Lock. Use it in a Finally block.")]
public sealed class ReleaseLock : AsyncCodeActivity
{
    internal const string HandleDescription = "Handle from Acquire Lock. An empty handle or one that was already released is ignored.";
    internal const string WasHeldDescription = "True when the job held the lock until now. False when the lock was lost, already released or never taken.";
    private const string Name = "Release Lock";

    /// <summary>Creates a Release Lock activity.</summary>
    public ReleaseLock() => DisplayName = Name;

    /// <summary>Handle from <see cref="AcquireLock"/>. An empty handle or one that was already released is ignored.</summary>
    [RequiredArgument]
    [Description(HandleDescription)]
    public InArgument<LockHandle?> Handle { get; set; } = new();

    /// <summary>True when the job held the lock until now. False when it was lost, already released or never taken.</summary>
    [Description(WasHeldDescription)]
    public OutArgument<bool> WasHeld { get; set; } = new();

    /// <inheritdoc />
    protected override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        var handle = Handle.Get(context);
        context.UserState = handle;
        var done = new TaskCompletionSource<(bool, string?)?>(state, TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try
            {
                done.SetResult(handle?.Session is { IsClosed: false } session
                    ? await session.EndAsync().ConfigureAwait(false) : null);
            }
            catch (Exception ex) { done.SetException(ex); }
            callback(done.Task);
        });
        return done.Task;
    }

    /// <inheritdoc />
    protected override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        var end = ((Task<(bool Held, string? Problem)?>)result).GetAwaiter().GetResult();
        if (end is { } ended)
            CoordinationDiagnostics.Shared.Ended(context, DisplayName, ((LockHandle)context.UserState).Target!, ended);
        WasHeld.Set(context, end?.Held == true);
    }
}
