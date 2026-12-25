using System.Net.Sockets;
using System.Text.RegularExpressions;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using Super.Messaging.Activities;

namespace Super.Messaging.RabbitMQ.Activities;

/// <summary>Keeps the broker's error name and drops texts that can contain users, hosts or entity names.</summary>
internal static class RabbitMqError
{
    // A close reason looks like "NOT_FOUND - no queue 'orders' in vhost '/'".
    private static readonly Regex Name = new("^[A-Z_]+(?= - |$)", RegexOptions.CultureInvariant);

    internal static BrokerException Wrap(string action, Exception error)
    {
        if (error is BrokerException known) return known;
        return error switch
        {
            PublishReturnException => new("RabbitMQ found no queue for this exchange and routing key. " +
                "The message was not stored.", "NO_ROUTE"),
            PublishException => new("RabbitMQ did not accept the message.", "basic.nack"),
            _ => new($"RabbitMQ could not {action}.", Code(error))
        };
    }

    internal static string Code(ShutdownEventArgs? reason)
    {
        if (reason == null) return "Closed";
        var name = Name.Match(reason.ReplyText ?? "");
        return name.Success ? $"{reason.ReplyCode} {name.Value}" : reason.ReplyCode.ToString();
    }

    private static string Code(Exception error)
    {
        for (var current = error; current != null; current = current.InnerException)
        {
            switch (current)
            {
                case OperationInterruptedException { ShutdownReason: { } reason }: return Code(reason);
                case PossibleAuthenticationFailureException: return "ACCESS_REFUSED";
                case SocketException socket: return socket.SocketErrorCode.ToString();
                case System.Security.Authentication.AuthenticationException: return "TLS";
            }
            if (current.InnerException == null) return current.GetType().Name;
        }
        return error.GetType().Name;
    }
}
