using Azure.Messaging.ServiceBus;
using Super.Messaging.Activities;

namespace Super.Messaging.ServiceBus.Activities;

/// <summary>Keeps the reason and drops the service's text, which names the namespace and the entity.</summary>
internal static class ServiceBusError
{
    internal static BrokerException Wrap(string action, Exception error) => error switch
    {
        BrokerException known => known,
        ServiceBusException { Reason: ServiceBusFailureReason.MessageLockLost } => new(
            "The lock on this message has expired. Service Bus will deliver it again. For long work, raise " +
            "Maximum processing time on Service Bus Connection.", nameof(ServiceBusFailureReason.MessageLockLost)),
        ServiceBusException failure => new($"Service Bus could not {action}.", failure.Reason.ToString()),
        UnauthorizedAccessException => new($"Service Bus could not {action}. The shared access policy is wrong " +
            "or lacks the right to send or listen.", "Unauthorized"),
        // The service answers a plain receiver on a session queue with this error.
        InvalidOperationException => new($"Service Bus could not {action}. Receiving from a queue or subscription " +
            "that requires sessions is not supported.", "InvalidOperation"),
        ArgumentException => new($"Service Bus could not {action}. A name or value is not allowed. A connection " +
            "string with EntityPath only works with that queue or topic.", "InvalidArgument"),
        _ => new($"Service Bus could not {action}.", error.GetType().Name)
    };
}
