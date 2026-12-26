using System.Activities;
using System.ComponentModel;
using System.Net;
using System.Security;
using RabbitMQ.Client;
using Super.Messaging.Activities;

namespace Super.Messaging.RabbitMQ.Activities;

/// <summary>Connects to one RabbitMQ virtual host for the activities in its body.</summary>
[DisplayName("RabbitMQ Connection")]
[Description("Connects to a RabbitMQ virtual host and runs the messaging activities inside it.")]
public sealed class RabbitMqConnection : BrokerConnection
{
    internal const string HostDescription = "DNS name of the broker. It must match the server certificate when TLS is on.";
    internal const string PortDescription = "Broker port. Empty or 0 uses 5671 with TLS and 5672 without it.";
    internal const string VirtualHostDescription = "Virtual host that contains the queues and exchanges. Empty uses the default host /.";
    internal const string UsernameDescription = "RabbitMQ user. Read it from Get Credential.";
    internal const string PasswordDescription = "Password as a SecureString, for example from Get Credential.";
    internal const string UseTlsDescription = "Encrypts the connection and checks the server certificate against the operating system's trusted roots. Turn it off only for a local test broker.";
    internal const string ExchangeDescription = "Exchange used by Publish Message. Empty uses the default exchange, where the destination is a queue name.";
    internal const string DeadLetterExchangeDescription = "Existing exchange that receives a copy with the reason from Dead-letter Message. Bind a queue to it first. Empty turns Dead-letter Message off.";

    /// <summary>Creates the scope with a display name that UiPath treats as private.</summary>
    public RabbitMqConnection() : base("RabbitMQ Connection") { }

    /// <summary>DNS name of the broker.</summary>
    [RequiredArgument, Description(HostDescription)]
    public InArgument<string> Host { get; set; } = new();

    /// <summary>Broker port. Zero selects the default for the TLS setting.</summary>
    [Description(PortDescription)]
    public InArgument<int> Port { get; set; } = new();

    /// <summary>Virtual host. Empty selects <c>/</c>.</summary>
    [Description(VirtualHostDescription)]
    public InArgument<string> VirtualHost { get; set; } = new();

    /// <summary>RabbitMQ user name.</summary>
    [RequiredArgument, Description(UsernameDescription)]
    public InArgument<string> Username { get; set; } = new();

    /// <summary>Password for the user.</summary>
    [RequiredArgument, Description(PasswordDescription)]
    public InArgument<SecureString> Password { get; set; } = new();

    /// <summary>Whether to use TLS. Defaults to true.</summary>
    [Description(UseTlsDescription)]
    public InArgument<bool> UseTls { get; set; } = true;

    /// <summary>Exchange for published messages. Empty selects the default exchange.</summary>
    [Description(ExchangeDescription)]
    public InArgument<string> Exchange { get; set; } = new();

    /// <summary>Exchange for dead-letter copies. Empty turns dead-lettering off.</summary>
    [Description(DeadLetterExchangeDescription)]
    public InArgument<string> DeadLetterExchange { get; set; } = new();

    // Tests replace the connection here. It has no default, so that creating the activity never loads the client.
    internal Func<ConnectionFactory, CancellationToken, Task<IConnection>>? Connect { get; set; }

    /// <inheritdoc />
    protected override Func<CancellationToken, Task<BrokerSession>> PrepareSession(NativeActivityContext context,
        TimeSpan timeout)
    {
        var host = Host.Get(context);
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Set Host.", nameof(Host));
        var port = Port?.Get(context) ?? 0;
        if (port is < 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(Port), "Set Port between 0 and 65535.");
        var virtualHost = VirtualHost?.Get(context);
        var factory = new ConnectionFactory
        {
            HostName = host,
            Port = port == 0 ? AmqpTcpEndpoint.UseDefaultPort : port,
            VirtualHost = string.IsNullOrEmpty(virtualHost) ? ConnectionFactory.DefaultVHost : virtualHost,
            UserName = Username.Get(context) ?? throw new ArgumentNullException(nameof(Username), "Set Username."),
            Password = new NetworkCredential(string.Empty,
                Password.Get(context) ?? throw new ArgumentNullException(nameof(Password), "Set Password.")).Password,
            Ssl = new SslOption(host, enabled: UseTls?.Get(context) != false),
            ClientProvidedName = "M.Super.Messaging.RabbitMQ.Activities",
            RequestedConnectionTimeout = timeout,
            ContinuationTimeout = timeout,
            // After a silent reconnect the client drops acknowledgements for older messages without an
            // error. Fail instead, so that the workflow knows the messages will come back.
            AutomaticRecoveryEnabled = false,
            TopologyRecoveryEnabled = false
        };
        var exchange = Exchange?.Get(context) ?? "";
        var deadLetterExchange = DeadLetterExchange?.Get(context);
        return async token =>
        {
            try
            {
                var connection = await (Connect?.Invoke(factory, token) ?? factory.CreateConnectionAsync(token)).ConfigureAwait(false);
                return new RabbitMqSession(connection, exchange, deadLetterExchange);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw RabbitMqError.Wrap("connect", ex);
            }
        };
    }
}
