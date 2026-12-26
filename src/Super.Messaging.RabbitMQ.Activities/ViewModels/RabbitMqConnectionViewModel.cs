using System.Activities.DesignViewModels;
using System.Security;
using Super.Messaging.Activities.ViewModels;

namespace Super.Messaging.RabbitMQ.Activities.ViewModels;

/// <summary>Studio designer for <see cref="RabbitMqConnection"/>.</summary>
public sealed class RabbitMqConnectionViewModel : BrokerConnectionViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public RabbitMqConnectionViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="RabbitMqConnection.Host"/>
    public DesignInArgument<string> Host { get; set; } = new();

    /// <inheritdoc cref="RabbitMqConnection.Port"/>
    public DesignInArgument<int> Port { get; set; } = new();

    /// <inheritdoc cref="RabbitMqConnection.VirtualHost"/>
    public DesignInArgument<string> VirtualHost { get; set; } = new();

    /// <inheritdoc cref="RabbitMqConnection.Username"/>
    public DesignInArgument<string> Username { get; set; } = new();

    /// <inheritdoc cref="RabbitMqConnection.Password"/>
    public DesignInArgument<SecureString> Password { get; set; } = new();

    /// <inheritdoc cref="RabbitMqConnection.UseTls"/>
    public DesignInArgument<bool> UseTls { get; set; } = new();

    /// <inheritdoc cref="RabbitMqConnection.Exchange"/>
    public DesignInArgument<string> Exchange { get; set; } = new();

    /// <inheritdoc cref="RabbitMqConnection.DeadLetterExchange"/>
    public DesignInArgument<string> DeadLetterExchange { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(Host, 1, "Host", RabbitMqConnection.HostDescription, principal: true, required: true);
        Configure(Port, 2, "Port", RabbitMqConnection.PortDescription);
        Configure(VirtualHost, 3, "Virtual host", RabbitMqConnection.VirtualHostDescription, principal: true);
        Configure(Username, 4, "Username", RabbitMqConnection.UsernameDescription, principal: true, required: true);
        Configure(Password, 5, "Password", RabbitMqConnection.PasswordDescription, principal: true, required: true);
        Configure(UseTls, 6, "Use TLS", RabbitMqConnection.UseTlsDescription);
        Configure(Exchange, 7, "Exchange", RabbitMqConnection.ExchangeDescription);
        Configure(DeadLetterExchange, 8, "Dead-letter exchange", RabbitMqConnection.DeadLetterExchangeDescription);
    }
}
