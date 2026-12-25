using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;
using Super.Messaging.Activities.ViewModels;

namespace Super.Messaging.Kafka.Activities.ViewModels;

/// <summary>Studio designer for <see cref="KafkaConnection"/>.</summary>
public sealed class KafkaConnectionViewModel : BrokerConnectionViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public KafkaConnectionViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="KafkaConnection.BootstrapServers"/>
    public DesignInArgument<string> BootstrapServers { get; set; } = new();

    /// <inheritdoc cref="KafkaConnection.GroupId"/>
    public DesignInArgument<string> GroupId { get; set; } = new();

    /// <inheritdoc cref="KafkaConnection.Authentication"/>
    public DesignProperty<KafkaAuthentication> Authentication { get; set; } = new();

    /// <inheritdoc cref="KafkaConnection.Username"/>
    public DesignInArgument<string> Username { get; set; } = new();

    /// <inheritdoc cref="KafkaConnection.Password"/>
    public DesignInArgument<SecureString> Password { get; set; } = new();

    /// <inheritdoc cref="KafkaConnection.UseTls"/>
    public DesignInArgument<bool> UseTls { get; set; } = new();

    /// <inheritdoc cref="KafkaConnection.StartPosition"/>
    public DesignProperty<KafkaStartPosition> StartPosition { get; set; } = new();

    /// <inheritdoc cref="KafkaConnection.DeadLetterTopic"/>
    public DesignInArgument<string> DeadLetterTopic { get; set; } = new();

    /// <inheritdoc cref="KafkaConnection.MaxProcessingTime"/>
    public DesignInArgument<TimeSpan> MaxProcessingTime { get; set; } = new();

    /// <inheritdoc cref="KafkaConnection.ClientSettings"/>
    public DesignInArgument<Dictionary<string, string>> ClientSettings { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(BootstrapServers, 1, "Bootstrap servers", KafkaConnection.BootstrapServersDescription, principal: true, required: true);
        Configure(GroupId, 2, "Group ID", KafkaConnection.GroupIdDescription, principal: true);
        Configure(Authentication, 3, "Authentication", KafkaConnection.AuthenticationDescription, principal: true);
        Dropdown(Authentication, value => value switch
        {
            KafkaAuthentication.ScramSha256 => "SCRAM-SHA-256",
            KafkaAuthentication.ScramSha512 => "SCRAM-SHA-512",
            _ => value.ToString()
        });
        Configure(Username, 4, "Username", KafkaConnection.UsernameDescription, principal: true);
        Configure(Password, 5, "Password", KafkaConnection.PasswordDescription, principal: true);
        Configure(UseTls, 6, "Use TLS", KafkaConnection.UseTlsDescription);
        Configure(StartPosition, 7, "Start position", KafkaConnection.StartPositionDescription);
        Dropdown(StartPosition, value => value.ToString());
        Configure(DeadLetterTopic, 8, "Dead-letter topic", KafkaConnection.DeadLetterTopicDescription);
        Configure(MaxProcessingTime, 9, "Maximum processing time", KafkaConnection.MaxProcessingTimeDescription);
        Configure(ClientSettings, 10, "Client settings", KafkaConnection.ClientSettingsDescription);
    }

    private static void Dropdown<T>(DesignProperty<T> property, Func<T, string> label) where T : struct, Enum
    {
        property.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        property.ConfigureDataSource(source => source
            .WithId(value => value.ToString()).WithLabel(label).WithData(Enum.GetValues<T>()));
    }
}
