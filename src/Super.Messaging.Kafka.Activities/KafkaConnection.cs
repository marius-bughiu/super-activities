using System.Activities;
using System.ComponentModel;
using System.Net;
using System.Security;
using Confluent.Kafka;
using Super.Messaging.Activities;

namespace Super.Messaging.Kafka.Activities;

/// <summary>Connects to one Kafka cluster for the activities in its body.</summary>
[DisplayName("Kafka Connection")]
[Description("Connects to a Kafka cluster and runs the messaging activities inside it.")]
public sealed class KafkaConnection : BrokerConnection
{
    internal const string BootstrapServersDescription = "Comma-separated broker addresses with ports, such as kafka1.example:9093.";
    internal const string GroupIdDescription = "Consumer group that shares the messages between robots. Use the same value for every job of one process. Needed to receive messages.";
    internal const string AuthenticationDescription = "Sign-in method. Choose Plain or Scram to use Username and Password.";
    internal const string UsernameDescription = "Kafka user or API key. Read it from Get Credential.";
    internal const string PasswordDescription = "Password or API secret as a SecureString, for example from Get Credential.";
    internal const string UseTlsDescription = "Encrypts the connection and checks the server certificate. Turn it off only for a local test broker.";
    internal const string StartPositionDescription = "Where the group starts when it has no committed offset yet. Latest skips messages published before the first run has joined.";
    internal const string DeadLetterTopicDescription = "Topic for Dead-letter Message. Empty uses the source topic name followed by .dead-letter. Create the topic first if the cluster does not create topics itself.";
    internal const string MaxProcessingTimeDescription = "How long the connection keeps its partitions while a received message is unsettled. After that another consumer gets the message.";
    internal const string ClientSettingsDescription = "More librdkafka settings, such as ssl.ca.location. Settings that this activity controls are rejected.";
    private static readonly TimeSpan DefaultProcessingTime = TimeSpan.FromMinutes(30);

    // They have their own property, or the acknowledgement and confirmation rules depend on them.
    private static readonly HashSet<string> Reserved = new()
    {
        "bootstrap.servers", "metadata.broker.list", "group.id", "auto.offset.reset", "security.protocol", "sasl.username",
        "sasl.password", "enable.auto.commit", "enable.auto.offset.store", "enable.partition.eof",
        "acks", "request.required.acks", "message.timeout.ms", "delivery.timeout.ms"
    };
    private static readonly string[] Mechanism = { "sasl.mechanism", "sasl.mechanisms" };

    /// <summary>Creates the scope with a display name that UiPath treats as private.</summary>
    public KafkaConnection() : base("Kafka Connection") { }

    /// <summary>Comma-separated broker addresses.</summary>
    [RequiredArgument, Description(BootstrapServersDescription)]
    public InArgument<string> BootstrapServers { get; set; } = new();

    /// <summary>Consumer group. Only needed to receive messages.</summary>
    [Description(GroupIdDescription)]
    public InArgument<string> GroupId { get; set; } = new();

    /// <summary>Sign-in method. Defaults to none.</summary>
    [Description(AuthenticationDescription)]
    public KafkaAuthentication Authentication { get; set; }

    /// <summary>Kafka user name.</summary>
    [Description(UsernameDescription)]
    public InArgument<string> Username { get; set; } = new();

    /// <summary>Password for the user.</summary>
    [Description(PasswordDescription)]
    public InArgument<SecureString> Password { get; set; } = new();

    /// <summary>Whether to use TLS. Defaults to true.</summary>
    [Description(UseTlsDescription)]
    public InArgument<bool> UseTls { get; set; } = true;

    /// <summary>First position of a new consumer group. Defaults to the oldest message.</summary>
    [Description(StartPositionDescription)]
    public KafkaStartPosition StartPosition { get; set; }

    /// <summary>Topic for dead-letter copies. Empty adds <c>.dead-letter</c> to the source topic.</summary>
    [Description(DeadLetterTopicDescription)]
    public InArgument<string> DeadLetterTopic { get; set; } = new();

    /// <summary>How long an unsettled message may hold its partition. Defaults to 30 minutes.</summary>
    [Description(MaxProcessingTimeDescription)]
    public InArgument<TimeSpan> MaxProcessingTime { get; set; } = DefaultProcessingTime;

    /// <summary>More librdkafka settings by name.</summary>
    [Description(ClientSettingsDescription)]
    public InArgument<Dictionary<string, string>> ClientSettings { get; set; } = new();

    // Lets tests inspect the settings. It has no default, so that creating the activity never loads the client.
    internal Func<KafkaOptions, KafkaSession>? Open { get; set; }

    /// <inheritdoc />
    protected override Func<CancellationToken, Task<BrokerSession>> PrepareSession(NativeActivityContext context,
        TimeSpan timeout)
    {
        var servers = BootstrapServers.Get(context);
        if (string.IsNullOrWhiteSpace(servers)) throw new ArgumentException("Set BootstrapServers.", nameof(BootstrapServers));
        var username = Username?.Get(context);
        var password = Password?.Get(context);
        var signIn = Authentication != KafkaAuthentication.None;
        if (signIn && string.IsNullOrEmpty(username)) throw new ArgumentException("Set Username.", nameof(Username));
        if (signIn && password == null) throw new ArgumentNullException(nameof(Password), "Set Password.");
        if (!signIn && !string.IsNullOrEmpty(username))
            throw new ArgumentException("Set Authentication to use Username and Password.", nameof(Authentication));
        var processingTime = MaxProcessingTime?.Get(context) ?? DefaultProcessingTime;
        if (processingTime <= TimeSpan.Zero || processingTime > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(MaxProcessingTime), "Set MaxProcessingTime above zero and up to one day.");
        var settings = ClientSettings?.Get(context) ?? new();
        // The names with "dotnet." belong to the .NET client. They can turn off the confirmation of a message.
        if (settings.Keys.FirstOrDefault(name => Reserved.Contains(name) || name.StartsWith("dotnet.", StringComparison.Ordinal) ||
                signIn && Mechanism.Contains(name)) is { } reserved)
            throw new ArgumentException($"Remove {reserved} from ClientSettings. Kafka Connection controls it.", nameof(ClientSettings));

        var tls = UseTls?.Get(context) != false;
        var client = new ClientConfig
        {
            BootstrapServers = servers,
            ClientId = "M.Super.Messaging.Kafka.Activities",
            // Kerberos and OAuth come from the client settings. Use TLS applies to them as well.
            SecurityProtocol = signIn || Mechanism.Any(settings.ContainsKey)
                ? tls ? SecurityProtocol.SaslSsl : SecurityProtocol.SaslPlaintext
                : tls ? SecurityProtocol.Ssl : SecurityProtocol.Plaintext
        };
        if (signIn)
        {
            client.SaslMechanism = Authentication switch
            {
                KafkaAuthentication.Plain => SaslMechanism.Plain,
                KafkaAuthentication.ScramSha256 => SaslMechanism.ScramSha256,
                _ => SaslMechanism.ScramSha512
            };
            client.SaslUsername = username;
            client.SaslPassword = new NetworkCredential(string.Empty, password).Password;
        }
        var options = new KafkaOptions(client, new(settings), GroupId?.Get(context), StartPosition,
            DeadLetterTopic?.Get(context), timeout, processingTime);
        return _ =>
        {
            KafkaNative.EnsureLoaded(Library.Load);
            return Task.FromResult<BrokerSession>(Open?.Invoke(options) ?? new KafkaSession(options));
        };
    }
}
