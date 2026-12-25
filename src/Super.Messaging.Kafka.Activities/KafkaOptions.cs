using Confluent.Kafka;

namespace Super.Messaging.Kafka.Activities;

internal sealed record KafkaOptions(ClientConfig Client, Dictionary<string, string> Settings, string? GroupId,
    KafkaStartPosition StartPosition, string? DeadLetterTopic, TimeSpan Timeout, TimeSpan ProcessingTime)
{
    // End before the scope does, so that the error can name the cause. The client looks for expired messages
    // once per second.
    internal TimeSpan Limit => TimeSpan.FromSeconds(Math.Max(Timeout.TotalSeconds - 2, Timeout.TotalSeconds / 2));

    internal ProducerConfig Producer() => Apply(new ProducerConfig(Copy())
    {
        // Every replica in sync confirms a message once, even after a retry.
        EnableIdempotence = true,
        MessageTimeoutMs = Math.Max(1, (int)Limit.TotalMilliseconds),
        // A cluster needs a moment to create a topic. Without this limit, a message for a missing topic expires
        // first and the error does not name the cause.
        TopicMetadataPropagationMaxMs = (int)Math.Min(10_000, Limit.TotalMilliseconds / 2),
        // Put a key in the same partition as the Java clients do.
        Partitioner = Partitioner.Murmur2Random
    });

    internal ConsumerConfig Consumer() => Apply(new ConsumerConfig(Copy())
    {
        GroupId = GroupId,
        // Also when the stored position has expired. The consumer itself finds a start at the end.
        AutoOffsetReset = AutoOffsetReset.Earliest,
        // Only an acknowledged message may move the committed offset.
        EnableAutoCommit = false,
        EnableAutoOffsetStore = false,
        // A robot that joins or leaves must not make the others lose messages they are working on.
        PartitionAssignmentStrategy = PartitionAssignmentStrategy.CooperativeSticky,
        // A killed job blocks its group for this long. The usual 45 seconds would exceed the default timeout
        // of the next job. A background thread sends the heartbeats, so slow robot work does not matter here.
        SessionTimeoutMs = 20_000,
        // A robot takes few messages at a time. The default would download up to 64 MB ahead.
        QueuedMinMessages = 100,
        QueuedMaxMessagesKbytes = 4096
    });

    // The typed configurations write into the dictionary that they are given.
    private Dictionary<string, string> Copy() => new(Client);

    private T Apply<T>(T config) where T : Config
    {
        foreach (var (name, value) in Settings) config.Set(name, value);
        return config;
    }
}
