using System.Activities;
using System.ComponentModel;
using Super.Shared;

namespace Super.Messaging.Activities;

/// <summary>Base of the activities that use the enclosing connection scope.</summary>
public abstract class BrokerActivity : AsyncCodeActivity
{
    private protected BrokerActivity(string title)
    {
        Title = title;
        DisplayName = PrivateName(title);
    }

    private protected string Title { get; }

    /// <summary>
    /// Always true. Super's argument capture skips the values and fault messages of this activity.
    /// </summary>
    [Browsable(false)]
    public bool Private => true;

    // UiPath leaves the values of activities named "Private: ..." out of Verbose logs.
    internal static string PrivateName(string title) => "Private: " + title;

    /// <summary>Reads the arguments on the workflow thread. The result runs outside of it.</summary>
    private protected abstract Func<CancellationToken, Task<BrokerMessage[]>> Prepare(AsyncCodeActivityContext context,
        LiveConnection live);

    private protected virtual void Finish(AsyncCodeActivityContext context, BrokerMessage[] messages) { }

    /// <inheritdoc />
    protected sealed override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        var live = LiveConnection.Find(context) ?? throw new InvalidOperationException(
            $"{Title} has no open connection. Place it inside a connection scope, such as Kafka Connection, " +
            "in the same workflow file.");
        var work = Prepare(context, live);
        var stop = new CancellationTokenSource();
        context.UserState = stop;
        return AsyncStep.Begin(() => work(stop.Token), stop, callback, state);
    }

    /// <inheritdoc />
    protected sealed override void Cancel(AsyncCodeActivityContext context) =>
        ((CancellationTokenSource)context.UserState).Cancel();

    /// <inheritdoc />
    protected sealed override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        using var stop = (CancellationTokenSource)context.UserState;
        // Messages that arrived during a cancellation stay unsettled and are delivered again.
        if (context.IsCancellationRequested) context.MarkCanceled();
        else Finish(context, ((Task<BrokerMessage[]>)result).GetAwaiter().GetResult());
    }

    private protected Func<CancellationToken, Task<BrokerMessage[]>> Settle(LiveConnection live,
        BrokerCapabilities operation, BrokerMessage? message,
        Func<BrokerSession, BrokerDelivery, CancellationToken, Task> settle)
    {
        if (message == null) throw new ArgumentNullException("Message", "Set Message to a received message.");
        return token => live.SettleAsync(operation, Title, message, settle, token);
    }

    private protected static string Text(string? value, string name) => string.IsNullOrWhiteSpace(value)
        ? throw new ArgumentException($"Set {name}.", name) : value;

    private protected static int Count(int value, string name) => value is >= 1 and <= 1000
        ? value : throw new ArgumentOutOfRangeException(name, $"Set {name} between 1 and 1000.");

    internal static TimeSpan Duration(TimeSpan value, string name) => value > TimeSpan.Zero && value <= TimeSpan.FromDays(1)
        ? value : throw new ArgumentOutOfRangeException(name, $"Set {name} above zero and up to one day.");
}
