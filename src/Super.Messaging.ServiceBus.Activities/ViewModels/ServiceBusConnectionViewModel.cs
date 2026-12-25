using System.Activities.DesignViewModels;
using System.Security;
using Super.Messaging.Activities.ViewModels;

namespace Super.Messaging.ServiceBus.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ServiceBusConnection"/>.</summary>
public sealed class ServiceBusConnectionViewModel : BrokerConnectionViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ServiceBusConnectionViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ServiceBusConnection.ConnectionString"/>
    public DesignInArgument<SecureString> ConnectionString { get; set; } = new();

    /// <inheritdoc cref="ServiceBusConnection.UseWebSockets"/>
    public DesignInArgument<bool> UseWebSockets { get; set; } = new();

    /// <inheritdoc cref="ServiceBusConnection.MaxProcessingTime"/>
    public DesignInArgument<TimeSpan> MaxProcessingTime { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(ConnectionString, 1, "Connection string", ServiceBusConnection.ConnectionStringDescription, principal: true, required: true);
        Configure(UseWebSockets, 2, "Use WebSockets", ServiceBusConnection.UseWebSocketsDescription);
        Configure(MaxProcessingTime, 3, "Maximum processing time", ServiceBusConnection.MaxProcessingTimeDescription);
    }
}
