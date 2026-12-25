using System.Activities;
using System.Activities.Statements;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Super.Messaging.Activities;
using Super.Messaging.Activities.Tests;
using Super.OpenTelemetry.Activities.Tests;
using Xunit;
using static Super.Messaging.Kafka.Activities.Tests.ConsumerTests;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Super.Messaging.Kafka.Activities.Tests;

/// <summary>Runs against the container of tools/integration/kafka, for what the simulation leaves out.</summary>
public sealed class BrokerTests
{
    private const string Servers = "SUPER_KAFKA_SERVERS";
    private static readonly string Address = Environment.GetEnvironmentVariable(Servers) ?? "";
    private readonly string _topic = "orders-" + Guid.NewGuid().ToString("N");
    private readonly string _group = "robots-" + Guid.NewGuid().ToString("N");

    // The shortest session that a broker accepts by default.
    private static readonly Dictionary<string, string> Session = new()
    {
        ["session.timeout.ms"] = "6000", ["max.poll.interval.ms"] = "6000"
    };

    private static ClientConfig Client => new() { BootstrapServers = Address };

    private async Task CreateAsync(int partitions)
    {
        using var admin = new AdminClientBuilder(Client).Build();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = _topic, NumPartitions = partitions, ReplicationFactor = 1 }]);
    }

    private void Run(Dictionary<string, string>? settings, Func<Variable<BrokerMessage[]>, Activity[]> steps,
        KafkaStartPosition start = KafkaStartPosition.Earliest)
    {
        var messages = new Variable<BrokerMessage[]>("messages");
        var scope = Scope(Address, _group, steps(messages));
        ((Sequence)scope.Body!.Handler).Variables.Add(messages);
        scope.ClientSettings = settings == null ? new() : new InArgument<Dictionary<string, string>>(_ => settings);
        scope.StartPosition = start;
        WorkflowInvoker.Invoke(scope, TimeSpan.FromMinutes(2));
    }

    [IntegrationFact(Servers)]
    public async Task TransactionMarkersDoNotStopTheCommit()
    {
        await CreateAsync(partitions: 1);
        await CommitAcrossMarkers(Address, _topic, _group, Session);
    }

    [IntegrationFact(Servers)]
    public void TheNextJobStartsAtOnceWithTheOpenMessage()
    {
        // The default settings, with a session of twenty seconds. The first message creates the topic.
        Run(null, messages =>
        [
            new PublishMessage { Destination = _topic, Body = new InArgument<object>(_ => "a") },
            Receive(_topic, messages, seconds: 10), Bodies(messages, "a")
        ]);
        var clock = Stopwatch.StartNew();
        Run(null, messages => [Receive(_topic, messages, seconds: 10), Bodies(messages, "a"), Acknowledge(messages, 0)]);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 15);
        Assert.Equal(1, MockCluster.Committed(Address, _group, _topic));
    }

    [IntegrationFact(Servers)]
    public async Task AGroupThatStartsAtTheEndMissesNothingAfterItsFirstJob()
    {
        await CreateAsync(partitions: 1);
        PublishMessage Publish(string body) => new() { Destination = _topic, Body = new InArgument<object>(_ => body) };
        Run(null, messages => [Publish("old"), Receive(_topic, messages), Bodies(messages), Publish("a")], KafkaStartPosition.Latest);
        // The second job receives the message without acknowledging it.
        for (var i = 0; i < 2; i++)
            Run(null, messages => [Receive(_topic, messages, seconds: 10), Bodies(messages, "a")], KafkaStartPosition.Latest);
    }

    [IntegrationFact(Servers)]
    public async Task LongWorkDoesNotCostThePartition()
    {
        await CreateAsync(partitions: 1);
        Run(Session, messages =>
        [
            new PublishMessage { Destination = _topic, Body = new InArgument<object>(_ => "a") },
            Receive(_topic, messages, seconds: 10), new Delay { Duration = TimeSpan.FromSeconds(9) }, Acknowledge(messages, 0)
        ]);
        Assert.Equal(1, MockCluster.Committed(Address, _group, _topic));
    }

    [IntegrationFact(Servers)]
    public async Task AMessageFromAPartitionThatMovedCannotBeSettled()
    {
        await CreateAsync(partitions: 2);
        using (var producer = new ProducerBuilder<Null, string>(Client).Build())
            foreach (var partition in new[] { 0, 1 })
                await producer.ProduceAsync(new TopicPartition(_topic, partition), new Message<Null, string> { Value = $"{partition}" });
        MoveAPartition(Address, _topic, _group, Session);
    }

    [IntegrationFact(Servers)]
    public async Task ClosingDuringARebalanceTakesABoundedTime()
    {
        await CreateAsync(partitions: 4);
        await CloseDuringRebalances(Address, _topic, Session, KafkaStartPosition.Latest);
    }

    [IntegrationFact(Servers)]
    public async Task ADeadLetterCopyCarriesTheReason()
    {
        await CreateAsync(partitions: 1);
        Run(null, messages =>
        [
            new PublishMessage { Destination = _topic, Body = new InArgument<object>(_ => "a"), MessageId = "id-a" },
            Receive(_topic, messages, seconds: 10),
            new DeadLetterMessage { Message = new(context => messages.Get(context)[0]), Reason = "InvalidOrder" }
        ]);
        // The broker creates the missing topic.
        var copy = Assert.Single(MockCluster.ReadAll(Address, _topic + ".dead-letter"));
        Assert.Equal("a"u8.ToArray(), copy.Message.Value);
        Assert.True(copy.Message.Headers.TryGetLastBytes("dead-letter-reason", out var reason));
        Assert.Equal("InvalidOrder"u8.ToArray(), reason);
        Assert.Equal(1, MockCluster.Committed(Address, _group, _topic));
    }
}
