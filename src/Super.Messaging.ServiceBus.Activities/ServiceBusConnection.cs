using System.Activities;
using System.ComponentModel;
using System.Net;
using System.Security;
using Azure.Messaging.ServiceBus;
using Super.Messaging.Activities;

namespace Super.Messaging.ServiceBus.Activities;

/// <summary>Connects to one Azure Service Bus namespace for the activities in its body.</summary>
[DisplayName("Service Bus Connection")]
[Description("Connects to an Azure Service Bus namespace and runs the messaging activities inside it.")]
public sealed class ServiceBusConnection : BrokerConnection
{
    internal const string ConnectionStringDescription = "Connection string of a shared access policy as a SecureString. Use a policy with only the Send or Listen rights that the workflow needs.";
    internal const string UseWebSocketsDescription = "Connects through port 443 when a firewall blocks the AMQP port 5671.";
    internal const string MaxProcessingTimeDescription = "How long the lock of a received message is renewed while the workflow works on it. After that the message can be delivered again.";
    private static readonly TimeSpan DefaultProcessingTime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MaxAttempt = TimeSpan.FromHours(1);

    /// <summary>Creates the scope with a display name that UiPath treats as private.</summary>
    public ServiceBusConnection() : base("Service Bus Connection") { }

    /// <summary>Shared access connection string of the namespace, queue or topic.</summary>
    [RequiredArgument, Description(ConnectionStringDescription)]
    public InArgument<SecureString> ConnectionString { get; set; } = new();

    /// <summary>Whether to use AMQP over WebSockets on port 443. Defaults to false.</summary>
    [Description(UseWebSocketsDescription)]
    public InArgument<bool> UseWebSockets { get; set; } = false;

    /// <summary>How long to renew message locks. Defaults to 30 minutes.</summary>
    [Description(MaxProcessingTimeDescription)]
    public InArgument<TimeSpan> MaxProcessingTime { get; set; } = DefaultProcessingTime;

    // Tests replace the client here. It has no default, so that creating the activity never loads the client.
    internal Func<string, ServiceBusClientOptions, ServiceBusClient>? CreateClient { get; set; }

    /// <inheritdoc />
    protected override Func<CancellationToken, Task<BrokerSession>> PrepareSession(NativeActivityContext context,
        TimeSpan timeout)
    {
        var secret = ConnectionString.Get(context) ??
            throw new ArgumentNullException(nameof(ConnectionString), "Set ConnectionString.");
        var connectionString = new NetworkCredential(string.Empty, secret).Password;
        if (!IsComplete(connectionString))
            throw new ArgumentException("ConnectionString needs Endpoint, SharedAccessKeyName and SharedAccessKey. " +
                "Copy it from a shared access policy.", nameof(ConnectionString));
        var processingTime = MaxProcessingTime?.Get(context) ?? DefaultProcessingTime;
        if (processingTime < TimeSpan.Zero || processingTime > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(MaxProcessingTime), "Set MaxProcessingTime between zero and one day.");
        var options = new ServiceBusClientOptions
        {
            TransportType = UseWebSockets?.Get(context) == true
                ? ServiceBusTransportType.AmqpWebSockets : ServiceBusTransportType.AmqpTcp,
            // The client allows one hour at most for one attempt. The scope ends the operation in any case.
            RetryOptions = new ServiceBusRetryOptions { TryTimeout = timeout < MaxAttempt ? timeout : MaxAttempt }
        };
        // The client connects when it is first used.
        return _ => Task.FromResult<BrokerSession>(new ServiceBusSession(
            CreateClient?.Invoke(connectionString, options) ?? new ServiceBusClient(connectionString, options), processingTime));
    }

    private static bool IsComplete(string connectionString)
    {
        try
        {
            var parts = ServiceBusConnectionStringProperties.Parse(connectionString);
            return parts.Endpoint != null && (!string.IsNullOrEmpty(parts.SharedAccessSignature) ||
                (!string.IsNullOrEmpty(parts.SharedAccessKeyName) && !string.IsNullOrEmpty(parts.SharedAccessKey)));
        }
        // The parser's message can repeat parts of the value.
        catch (Exception ex) when (ex is FormatException or ArgumentException) { return false; }
    }
}
