using System.Activities;
using System.Activities.Statements;
using System.Text;
using Confluent.Kafka;
using Super.Messaging.Activities;
using Super.Messaging.Activities.Tests;
using Xunit;
using static Super.Messaging.Kafka.Activities.Tests.ConsumerTests;

namespace Super.Messaging.Kafka.Activities.Tests;

public sealed class PublishTests(MockCluster cluster) : IClassFixture<MockCluster>
{
    private readonly string _group = "robots-" + Guid.NewGuid().ToString("N");

    private static PublishMessage Publish(string topic, string body) => new()
    {
        Destination = topic, Body = new InArgument<object>(_ => body), MessageId = "id-" + body
    };

    private static Dictionary<string, string> Headers(ConsumeResult<byte[], byte[]> result) =>
        result.Message.Headers.ToDictionary(header => header.Key, header => Encoding.UTF8.GetString(header.GetValueBytes()));

    [Fact]
    public void AMessageKeepsItsKeyIdentityAndHeaders()
    {
        var topic = cluster.Topic();
        var headers = new Dictionary<string, string> { ["tenant"] = "north" };
        using var trace = new System.Diagnostics.Activity("job").SetIdFormat(System.Diagnostics.ActivityIdFormat.W3C).Start();
        // Publishing alone needs no consumer group.
        WorkflowInvoker.Invoke(Scope(cluster.Address, null, new PublishMessage
        {
            Destination = topic, Body = new InArgument<object>(_ => "plain text"), Key = "customer-1", MessageId = "id-1",
            CorrelationId = "order-1", Headers = new InArgument<Dictionary<string, string>>(_ => headers)
        }), Job.Limit);
        var result = Assert.Single(MockCluster.ReadAll(cluster.Address, topic));
        Assert.Equal("plain text"u8.ToArray(), result.Message.Value);
        Assert.Equal("customer-1"u8.ToArray(), result.Message.Key);
        Assert.Equal(new Dictionary<string, string>
        {
            ["tenant"] = "north", ["message-id"] = "id-1", ["correlation-id"] = "order-1",
            ["content-type"] = "text/plain; charset=utf-8", ["traceparent"] = trace.Id!
        }, Headers(result));
    }

    [Fact]
    public void AnOversizedMessageIsRefusedWithoutItsContent()
    {
        var error = Assert.Throws<BrokerException>(() =>
            WorkflowInvoker.Invoke(Scope(cluster.Address, null, Publish(cluster.Topic(), new string('x', 2_000_000))), Job.Limit));
        Assert.Equal("Kafka could not publish the message. Code: MsgSizeTooLarge.", error.Message);
        Assert.DoesNotContain("xxx", error.ToString());
    }

    [Fact]
    public void AMissingTopicIsNamedBeforeTheMessageExpires()
    {
        var topic = cluster.Topic();
        cluster.Hide(topic);
        // The client fails a second message at once and with another code.
        Activity Refused() => Expect(Publish(topic, "a"), error =>
            Assert.Equal("Kafka could not publish the message. Code: UnknownTopicOrPart.", error.Message));
        var scope = Scope(cluster.Address, null, Refused(), Refused(), new Step(() => cluster.Show(topic)),
            // The client notices the new topic within a second or two.
            new Delay { Duration = TimeSpan.FromSeconds(3) }, Publish(topic, "b"));
        scope.Timeout = TimeSpan.FromSeconds(8);
        WorkflowInvoker.Invoke(scope, Job.Limit);
        Assert.Equal("b"u8.ToArray(), Assert.Single(MockCluster.ReadAll(cluster.Address, topic)).Message.Value);
    }

    private void DeadLetter(string topic, Action<KafkaConnection>? configure, params Func<DeadLetterMessage, Activity>[] steps)
    {
        var messages = new Variable<BrokerMessage[]>("messages");
        DeadLetterMessage Step() => new()
        {
            Message = new(context => messages.Get(context)[0]), Reason = "InvalidOrder", Description = "No customer"
        };
        var scope = Scope(cluster.Address, _group, steps.Select(step => step(Step()))
            .Prepend(new ReceiveMessages { Source = topic, Messages = messages }).ToArray());
        ((Sequence)scope.Body!.Handler).Variables.Add(messages);
        configure?.Invoke(scope);
        WorkflowInvoker.Invoke(scope, Job.Limit);
    }

    [Theory]
    [InlineData(null, ".dead-letter")]
    [InlineData("failed-orders", null)]
    public void ADeadLetterCopyKeepsTheMessageAndRecordsTheReason(string? configured, string? suffix)
    {
        var topic = cluster.Topic();
        cluster.Send(topic, new Message<byte[], byte[]>
        {
            Key = [0xff, 1], Value = [0xfe, 2],
            Headers = new() { { "attempt", "1"u8.ToArray() }, { "attempt", "2"u8.ToArray() }, { "dead-letter-reason", "older"u8.ToArray() } }
        });
        DeadLetter(topic, scope => { if (configured != null) scope.DeadLetterTopic = configured; }, step => step);

        var name = configured ?? topic + suffix;
        // The simulation spreads messages without a known key over the partitions that it creates.
        var copy = Assert.Single(Enumerable.Range(0, 4).SelectMany(partition => MockCluster.ReadAll(cluster.Address, name, partition)));
        Assert.Equal(new byte[] { 0xff, 1 }, copy.Message.Key);
        Assert.Equal(new byte[] { 0xfe, 2 }, copy.Message.Value);
        Assert.Equal(["attempt=1", "attempt=2", "dead-letter-reason=InvalidOrder", "dead-letter-description=No customer", $"dead-letter-source={topic}/0/0"],
            copy.Message.Headers.Select(header => $"{header.Key}={Encoding.UTF8.GetString(header.GetValueBytes())}"));
        Assert.Equal(1, cluster.Committed(_group, topic));
    }

    [Fact]
    public void ARetryAfterAFailedCommitDoesNotRepeatTheCopy()
    {
        const short offsetCommit = 8;
        var topic = cluster.Topic();
        cluster.Create(topic + ".dead-letter");
        cluster.Send(topic, "a");
        DeadLetter(topic, null, step => new Sequence
        {
            Activities =
            {
                new Step(() => cluster.Fail(offsetCommit, ErrorCode.GroupAuthorizationFailed)),
                Expect(step, error => Assert.Equal("GroupAuthorizationFailed", error.Code))
            }
        }, step => step);
        Assert.Single(MockCluster.ReadAll(cluster.Address, topic + ".dead-letter"));
        Assert.Equal(1, cluster.Committed(_group, topic));
    }

    [Theory]
    [InlineData(ErrorCode.TopicAuthorizationFailed)]
    [InlineData(ErrorCode.UnknownTopicOrPart)]
    public void AMessageStaysOpenWhenItsCopyCannotBeStored(ErrorCode code)
    {
        const short produce = 0;
        var topic = cluster.Topic();
        cluster.Create(topic + ".dead-letter");
        cluster.Send(topic, "a");
        DeadLetter(topic, scope => scope.Timeout = TimeSpan.FromSeconds(8), step => new Sequence
        {
            Activities =
            {
                new Step(() =>
                {
                    if (code == ErrorCode.UnknownTopicOrPart) cluster.Hide(topic + ".dead-letter");
                    else cluster.Fail(produce, code);
                }),
                Expect(step, error => Assert.Equal($"Kafka could not publish the message. Code: {code}.", error.Message))
            }
        });
        cluster.Show(topic + ".dead-letter");
        Assert.Empty(MockCluster.ReadAll(cluster.Address, topic + ".dead-letter"));
        Assert.Null(cluster.Committed(_group, topic));
    }
}
