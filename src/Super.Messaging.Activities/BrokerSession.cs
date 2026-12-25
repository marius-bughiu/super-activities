namespace Super.Messaging.Activities;

/// <summary>Operations that a broker connection offers.</summary>
[Flags]
public enum BrokerCapabilities
{
    /// <summary>No operations.</summary>
    None = 0,
    /// <summary>Send a message and wait until the broker confirms it.</summary>
    Publish = 1,
    /// <summary>Take messages that stay unsettled until acknowledged.</summary>
    Receive = 2,
    /// <summary>Mark one received message as done.</summary>
    Acknowledge = 4,
    /// <summary>Return one received message for another delivery.</summary>
    Abandon = 8,
    /// <summary>Move one received message aside and record a reason.</summary>
    DeadLetter = 16,
    /// <summary>Read messages without taking them.</summary>
    Peek = 32
}

/// <summary>
/// A received message with the provider state needed to settle it. Derive from it to add that state.
/// It never leaves the connection scope.
/// </summary>
public class BrokerDelivery
{
    /// <summary>Wraps the message handed to the workflow.</summary>
    public BrokerDelivery(BrokerMessage message) => Message = message ?? throw new ArgumentNullException(nameof(message));

    /// <summary>The message handed to the workflow.</summary>
    public BrokerMessage Message { get; }
}

/// <summary>
/// One open broker connection. Provider packages derive from it and override the operations they
/// declare. The scope checks <see cref="Capabilities"/> first and makes one call at a time outside
/// the workflow thread. A call must end soon after its token is canceled. If it is still running five
/// seconds later, the scope makes no further calls and only closes the session.
/// Throw <see cref="BrokerException"/> for errors that the workflow should see. Any other exception is
/// replaced, because client errors can contain payloads or credentials.
/// </summary>
public abstract class BrokerSession : IAsyncDisposable
{
    /// <summary>Declares the broker name used in errors and the supported operations.</summary>
    protected BrokerSession(string provider, BrokerCapabilities capabilities)
    {
        Provider = provider ?? throw new ArgumentNullException(nameof(provider));
        Capabilities = capabilities;
    }

    /// <summary>The broker name shown in errors.</summary>
    public string Provider { get; }

    /// <summary>The operations this connection supports.</summary>
    public BrokerCapabilities Capabilities { get; }

    /// <summary>What to do instead of an operation that is missing here. Null adds no advice to the error.</summary>
    public virtual string? GetAlternative(BrokerCapabilities operation) => null;

    /// <summary>Sends a message and returns after the broker confirms it.</summary>
    public virtual Task PublishAsync(string destination, BrokerMessage message, CancellationToken token) =>
        throw new NotSupportedException();

    /// <summary>
    /// Returns as soon as messages are available, with at most <paramref name="maxMessages"/>, or an
    /// empty list after <paramref name="maxWait"/>.
    /// </summary>
    public virtual Task<IReadOnlyList<BrokerDelivery>> ReceiveAsync(string source, int maxMessages, TimeSpan maxWait,
        CancellationToken token) => throw new NotSupportedException();

    /// <summary>Marks one delivery as done.</summary>
    public virtual Task AcknowledgeAsync(BrokerDelivery delivery, CancellationToken token) =>
        throw new NotSupportedException();

    /// <summary>Returns one delivery to the broker for another attempt.</summary>
    public virtual Task AbandonAsync(BrokerDelivery delivery, CancellationToken token) =>
        throw new NotSupportedException();

    /// <summary>Moves one delivery aside and records why.</summary>
    public virtual Task DeadLetterAsync(BrokerDelivery delivery, string reason, string? description,
        CancellationToken token) => throw new NotSupportedException();

    /// <summary>Reads messages without taking them.</summary>
    public virtual Task<IReadOnlyList<BrokerMessage>> PeekAsync(string source, int maxMessages, CancellationToken token) =>
        throw new NotSupportedException();

    /// <summary>
    /// Closes the connection and leaves unsettled messages to the broker for redelivery. Can run while
    /// a canceled operation is still unwinding.
    /// </summary>
    public abstract ValueTask DisposeAsync();
}
