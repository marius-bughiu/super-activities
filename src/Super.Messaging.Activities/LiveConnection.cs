using System.Activities;

namespace Super.Messaging.Activities;

/// <summary>
/// The open session of one connection scope. Child activities find it as an execution property, so
/// it is unreachable outside the scope. Only this object knows which messages still need settling.
/// </summary>
internal sealed class LiveConnection
{
    internal static readonly BrokerMessage[] None = Array.Empty<BrokerMessage>();
    private const string Key = "io.github.marius_bughiu.super.broker";
    private static readonly TimeSpan CloseLimit = TimeSpan.FromSeconds(5);

    private readonly Func<CancellationToken, Task<BrokerSession>> _open;
    private readonly TimeSpan _timeout;
    private readonly CancellationTokenSource _closing = new();
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Dictionary<BrokerMessage, BrokerDelivery> _unsettled = new();
    private BrokerSession? _session;
    private bool _closed;
    // A provider call did not end. Another one would run at the same time.
    private volatile bool _stuck;

    internal LiveConnection(Func<CancellationToken, Task<BrokerSession>> open, TimeSpan timeout) =>
        (_open, _timeout) = (open, timeout);

    internal static LiveConnection? Find(ActivityContext context) =>
        new ExecutionProperties(context).Find(Key) as LiveConnection;

    internal void AddTo(NativeActivityContext context) => context.Properties.Add(Key, this);

    internal Task<BrokerMessage[]> OpenAsync(CancellationToken token) =>
        RunAsync("open the connection", TimeSpan.Zero, async stop =>
        {
            var session = await _open(stop).ConfigureAwait(false);
            lock (_unsettled)
            {
                if (!_closed)
                {
                    _session = session;
                    return None;
                }
            }
            // The scope ended while the client was still connecting.
            await session.DisposeAsync().ConfigureAwait(false);
            return None;
        }, token);

    internal Task<BrokerMessage[]> PublishAsync(string title, string destination, BrokerMessage message,
        CancellationToken token)
    {
        var session = Require(BrokerCapabilities.Publish, title);
        return RunAsync("publish the message", TimeSpan.Zero, async stop =>
        {
            await session.PublishAsync(destination, message, stop).ConfigureAwait(false);
            return None;
        }, token);
    }

    internal async Task<BrokerMessage[]> ReceiveAsync(string title, string source, int maxMessages, TimeSpan maxWait,
        CancellationToken token)
    {
        var session = Require(BrokerCapabilities.Receive, title);
        var deliveries = await RunAsync("receive messages", maxWait,
            stop => session.ReceiveAsync(source, maxMessages, maxWait, stop), token).ConfigureAwait(false);
        lock (_unsettled)
            foreach (var delivery in deliveries) _unsettled.Add(delivery.Message, delivery);
        return deliveries.Select(delivery => delivery.Message).ToArray();
    }

    internal async Task<BrokerMessage[]> PeekAsync(string title, string source, int maxMessages, CancellationToken token)
    {
        var session = Require(BrokerCapabilities.Peek, title);
        return (await RunAsync("peek messages", TimeSpan.Zero,
            stop => session.PeekAsync(source, maxMessages, stop), token).ConfigureAwait(false)).ToArray();
    }

    internal async Task<BrokerMessage[]> SettleAsync(BrokerCapabilities operation, string title, BrokerMessage message,
        Func<BrokerSession, BrokerDelivery, CancellationToken, Task> settle, CancellationToken token)
    {
        var session = Require(operation, title);
        BrokerDelivery? delivery;
        lock (_unsettled)
            if (!_unsettled.Remove(message, out delivery))
                throw new InvalidOperationException($"{title} cannot settle this message. It is already settled, " +
                    "was only peeked or was received through another connection scope.");
        try
        {
            return await RunAsync("settle the message", TimeSpan.Zero, async stop =>
            {
                await settle(session, delivery, stop).ConfigureAwait(false);
                return None;
            }, token).ConfigureAwait(false);
        }
        catch
        {
            // Let a retry inside the scope settle it again.
            lock (_unsettled) _unsettled[message] = delivery;
            throw;
        }
    }

    /// <summary>Stops running work and closes the session once. The wait is limited and errors are ignored.</summary>
    internal async Task CloseAsync()
    {
        BrokerSession? session;
        lock (_unsettled)
        {
            if (_closed) return;
            _closed = true;
            session = _session;
            _unsettled.Clear();
        }
        _closing.Cancel();
        if (session == null) return;
        try
        {
            await Observe(Task.Run(async () => await session.DisposeAsync().ConfigureAwait(false)))
                .WaitAsync(CloseLimit).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Unsettled messages go back to the broker when the connection is gone either way.
        }
    }

    private BrokerSession Require(BrokerCapabilities operation, string title)
    {
        var session = _session!;
        if (session.Capabilities.HasFlag(operation)) return session;
        var alternative = session.GetAlternative(operation);
        throw new NotSupportedException($"{session.Provider} does not support {title}." +
            (alternative == null ? "" : " " + alternative));
    }

    // One call at a time, because most client channels and consumers are not safe for concurrent use.
    private async Task<T> RunAsync<T>(string operation, TimeSpan extra, Func<CancellationToken, Task<T>> work,
        CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, _closing.Token);
        var stopping = stop.Token;
        await _turn.WaitAsync(stopping).ConfigureAwait(false);
        if (_stuck)
        {
            _turn.Release();
            throw new BrokerException("An earlier call was canceled or ran out of time, but the broker client has not stopped it. " +
                "Its outcome is unknown and this connection cannot be used any more. Repeat the work in a new connection scope. " +
                "The broker delivers unsettled messages again.");
        }
        var limit = _timeout + extra;
        stop.CancelAfter(limit);
        var running = Observe(Task.Run(() => work(stopping)));
        try
        {
            // Some clients block or ignore the token. Stop waiting for them all the same.
            return await running.WaitAsync(stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !_closing.IsCancellationRequested)
        {
            throw new TimeoutException($"The broker did not {operation} within {limit}. " +
                "Check the address, the network and the scope timeout.");
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or BrokerException))
        {
            // Client exceptions can carry the payload, the address or credentials.
            throw new BrokerException($"The broker client could not {operation}.", ex.GetType().Name);
        }
        finally
        {
            if (running.IsCompleted) _turn.Release();
            else _ = ReleaseAsync(running);
        }
    }

    // Lets a canceled call clean up before the next one starts, but does not wait for a stuck client.
    private async Task ReleaseAsync(Task running)
    {
        _stuck = await Task.WhenAny(running, Task.Delay(CloseLimit)).ConfigureAwait(false) != running;
        _turn.Release();
    }

    // A late failure would otherwise reach the host's unobserved exception handler with client details.
    private static TTask Observe<TTask>(TTask task) where TTask : Task
    {
        _ = task.ContinueWith(static done => _ = done.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }
}
