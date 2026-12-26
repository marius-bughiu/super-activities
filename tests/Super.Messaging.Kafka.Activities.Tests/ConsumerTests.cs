using System.Activities;
using System.Activities.Statements;
using Confluent.Kafka;
using Super.Messaging.Activities;
using Super.Messaging.Activities.Tests;
using Xunit;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Super.Messaging.Kafka.Activities.Tests;

public sealed class ConsumerTests(MockCluster cluster) : IClassFixture<MockCluster>
{
    private readonly string _group = "robots-" + Guid.NewGuid().ToString("N");

    internal static KafkaConnection Scope(string address, string? group, params Activity[] steps)
    {
        var body = new Sequence();
        foreach (var step in steps) body.Activities.Add(step);
        return new()
        {
            BootstrapServers = address, GroupId = group == null ? new() : new InArgument<string>(_ => group), UseTls = false,
            ClientSettings = new InArgument<Dictionary<string, string>>(_ => MockCluster.ShortSession),
            Body = new ActivityAction { Handler = body }
        };
    }

    /// <summary>Runs a scope with one variable for the messages of its receives.</summary>
    private KafkaConnection Scope(Func<Variable<BrokerMessage[]>, Activity[]> steps)
    {
        var messages = new Variable<BrokerMessage[]>("messages");
        var scope = Scope(cluster.Address, _group, steps(messages));
        ((Sequence)scope.Body!.Handler).Variables.Add(messages);
        return scope;
    }

    private void Run(Func<Variable<BrokerMessage[]>, Activity[]> steps, KafkaStartPosition start = KafkaStartPosition.Earliest)
    {
        var scope = Scope(steps);
        scope.StartPosition = start;
        WorkflowInvoker.Invoke(scope, Job.Limit);
    }

    // The wait is for a first message. A long one costs time only where a test expects no message.
    internal static ReceiveMessages Receive(string topic, Variable<BrokerMessage[]> messages, int maxMessages = 10, double seconds = 10) =>
        new() { Source = topic, MaxMessages = maxMessages, MaxWait = TimeSpan.FromSeconds(seconds), Messages = messages };

    /// <summary>Receives until there are enough messages. What a second partition returns later comes with the next receive only.</summary>
    private static Activity ReceiveAll(string topic, Variable<BrokerMessage[]> messages, int count, double seconds = 10)
    {
        var next = new Variable<BrokerMessage[]>("next");
        return new DoWhile(context => messages.Get(context).Length < count)
        {
            Variables = { next },
            Body = new Sequence
            {
                Activities =
                {
                    Receive(topic, next, seconds: seconds),
                    new Assign<BrokerMessage[]>
                    {
                        To = new(messages),
                        Value = new(context => (messages.Get(context) ?? Array.Empty<BrokerMessage>()).Concat(next.Get(context)).ToArray())
                    }
                }
            }
        };
    }

    internal static AcknowledgeMessage Acknowledge(Variable<BrokerMessage[]> messages, int index) =>
        new() { Message = new(context => messages.Get(context)[index]) };

    internal static Read<BrokerMessage[]> Bodies(Variable<BrokerMessage[]> messages, params string[] expected) =>
        new(messages, received => Assert.Equal(expected, received.Select(message => message.Text)));

    private string Topic(params string[] bodies)
    {
        var topic = cluster.Topic();
        foreach (var body in bodies) cluster.Send(topic, body);
        return topic;
    }

    [Fact]
    public void AReceiveReturnsAtMostTheRequestedNumberWithinTheWait()
    {
        var topic = Topic("a", "b", "c", "d", "e");
        var clock = new Stopwatch();
        Run(messages =>
        [
            Receive(topic, messages, 2), Bodies(messages, "a", "b"),
            new Step(clock.Start), Receive(topic, messages, 10, 30), new Step(clock.Stop), Bodies(messages, "c", "d", "e"),
            new Step(() =>
            {
                // It does not wait for more messages than there are.
                Assert.InRange(clock.Elapsed.TotalSeconds, 0, 10);
                clock.Restart();
            }),
            Receive(topic, messages, 10, 2), new Step(clock.Stop), Bodies(messages)
        ]);
        Assert.InRange(clock.Elapsed.TotalSeconds, 1.9, 10);
    }

    [Fact]
    public void OnlyAcknowledgedMessagesStayAway()
    {
        var topic = Topic("a", "b", "c");
        Run(messages => [Receive(topic, messages), Bodies(messages, "a", "b", "c"), Acknowledge(messages, 0)]);
        Run(messages => [Receive(topic, messages), Bodies(messages, "b", "c"), Acknowledge(messages, 0), Acknowledge(messages, 1)]);
        Run(messages => [Receive(topic, messages, seconds: 1), Bodies(messages)]);
    }

    [Fact]
    public void TheCommitStopsBeforeTheFirstOpenMessage()
    {
        var topic = Topic("a", "b", "c", "d");
        void Check(long? position) => Assert.Equal(position, cluster.Committed(_group, topic));
        Run(messages =>
        [
            Receive(topic, messages, 3),
            Acknowledge(messages, 2), new Step(() => Check(null)),
            Acknowledge(messages, 0), new Step(() => Check(1)),
            Receive(topic, messages), Bodies(messages, "d"),
            Acknowledge(messages, 0), new Step(() => Check(1))
        ]);
        // The open message comes back together with the settled ones after it.
        Run(messages =>
        [
            Receive(topic, messages), Bodies(messages, "b", "c", "d"),
            Acknowledge(messages, 1), Acknowledge(messages, 0), new Step(() => Check(3))
        ]);
        Run(messages => [Receive(topic, messages), Bodies(messages, "d")]);
    }

    [Fact]
    public void EveryPartitionHasItsOwnPosition()
    {
        var topic = cluster.Topic(partitions: 2);
        foreach (var partition in new[] { 0, 1 })
            for (var i = 0; i < 2; i++) cluster.Send(topic, $"{partition}{i}", partition);
        InArgument<BrokerMessage> Find(Variable<BrokerMessage[]> messages, string body) =>
            new(context => messages.Get(context).Single(message => message.Text == body));
        Run(messages =>
        [
            ReceiveAll(topic, messages, 4), new Read<BrokerMessage[]>(messages, received => Assert.Equal(4, received.Length)),
            new AcknowledgeMessage { Message = Find(messages, "01") },
            new AcknowledgeMessage { Message = Find(messages, "10") },
            new AcknowledgeMessage { Message = Find(messages, "11") }
        ]);
        Assert.Equal((null, 2), (cluster.Committed(_group, topic, 0), cluster.Committed(_group, topic, 1)));
    }

    [Fact]
    public Task TransactionMarkersDoNotStopTheCommit() =>
        CommitAcrossMarkers(cluster.Address, cluster.Topic(), _group, MockCluster.ShortSession);

    /// <summary>Settles messages whose offsets have gaps.</summary>
    internal static async Task CommitAcrossMarkers(string address, string topic, string group, Dictionary<string, string> settings)
    {
        using (var producer = new ProducerBuilder<Null, string>(new ProducerConfig { BootstrapServers = address, TransactionalId = topic }).Build())
        {
            producer.InitTransactions(TimeSpan.FromSeconds(30));
            foreach (var body in new[] { "a", "b", "c" })
            {
                // Every commit adds a marker with an offset of its own that no consumer receives.
                producer.BeginTransaction();
                await producer.ProduceAsync(topic, new Message<Null, string> { Value = body });
                producer.CommitTransaction(TimeSpan.FromSeconds(30));
            }
        }
        var messages = new Variable<BrokerMessage[]>("messages");
        Step Check(long? position) => new(() => Assert.Equal(position, MockCluster.Committed(address, group, topic)));
        var scope = Scope(address, group, new Sequence
        {
            Variables = { messages },
            Activities =
            {
                Receive(topic, messages, 3, 10), Bodies(messages, "a", "b", "c"),
                Acknowledge(messages, 1), Check(null), Acknowledge(messages, 0), Check(3), Acknowledge(messages, 2), Check(5)
            }
        });
        scope.ClientSettings = new InArgument<Dictionary<string, string>>(_ => settings);
        WorkflowInvoker.Invoke(scope, Job.Limit);
    }

    [Fact]
    public void AFailedCommitCanBeRetried()
    {
        const short offsetCommit = 8;
        var topic = Topic("a");
        Run(messages =>
        [
            Receive(topic, messages),
            new Step(() => cluster.Fail(offsetCommit, ErrorCode.GroupAuthorizationFailed)),
            Expect(Acknowledge(messages, 0), error =>
            {
                Assert.Equal("Kafka could not commit the offset. Code: GroupAuthorizationFailed.", error.Message);
                Assert.Null(cluster.Committed(_group, topic));
            }),
            Acknowledge(messages, 0)
        ]);
        Assert.Equal(1, cluster.Committed(_group, topic));
    }

    /// <summary>Requires a provider error and continues after it.</summary>
    internal static TryCatch Expect(Activity step, Action<BrokerException> check)
    {
        var error = new DelegateInArgument<BrokerException>();
        return new()
        {
            Try = new Sequence { Activities = { step, new Step(() => Assert.Fail("The step succeeded.")) } },
            Catches =
            {
                new Catch<BrokerException> { Action = new() { Argument = error, Handler = new Read<BrokerException>(error, check) } }
            }
        };
    }

    [Fact]
    public void LongWorkDoesNotCostThePartition()
    {
        var topic = Topic("a");
        var scope = Scope(messages =>
        [
            Receive(topic, messages),
            // Without polls the group would remove the consumer after two seconds.
            new Delay { Duration = TimeSpan.FromSeconds(5) }, Acknowledge(messages, 0)
        ]);
        var limits = new Dictionary<string, string>(MockCluster.ShortSession) { ["max.poll.interval.ms"] = "2000" };
        scope.ClientSettings = new InArgument<Dictionary<string, string>>(_ => limits);
        WorkflowInvoker.Invoke(scope, Job.Limit);
        Assert.Equal(1, cluster.Committed(_group, topic));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStuckWorkflowGivesItsPartitionsBack(bool commitFails)
    {
        const short offsetCommit = 8;
        var topic = Topic("a");
        // The simulation lets the next member wait for this long.
        var settings = new Dictionary<string, string>(MockCluster.ShortSession) { ["session.timeout.ms"] = "3000" };
        var scope = Scope(messages =>
        [
            Receive(topic, messages),
            // The message is still open after a failed commit, also when the workflow goes on without a retry.
            commitFails ? new Sequence
            {
                Activities =
                {
                    new Step(() => cluster.Fail(offsetCommit, ErrorCode.GroupAuthorizationFailed)),
                    Expect(Acknowledge(messages, 0), error => Assert.Equal("GroupAuthorizationFailed", error.Code))
                }
            } : new Sequence(),
            new Step(() =>
            {
                using var other = MockCluster.Consumer(cluster.Address, _group, settings);
                other.Subscribe(topic);
                Assert.Equal("a"u8.ToArray(), other.Consume(TimeSpan.FromSeconds(20))?.Message.Value);
                other.Unsubscribe();
                other.Consume(TimeSpan.FromMilliseconds(100));
            }),
            Expect(Acknowledge(messages, 0), error =>
            {
                Assert.Equal("PartitionRevoked", error.Code);
                Assert.Contains("raise Maximum processing time", error.Message);
            }),
            // The scope can go on with new messages. Joining the group again does not count as waiting for them.
            Receive(topic, messages, seconds: 1.5), Bodies(messages, "a"), Acknowledge(messages, 0)
        ]);
        scope.ClientSettings = new InArgument<Dictionary<string, string>>(_ => settings);
        // The failed commit must come before the limit.
        scope.MaxProcessingTime = TimeSpan.FromSeconds(commitFails ? 5 : 1);
        WorkflowInvoker.Invoke(scope, Job.Limit);
        Assert.Equal(1, cluster.Committed(_group, topic));
    }

    [Fact]
    public void AMessageFromAPartitionThatMovedCannotBeSettled()
    {
        var topic = cluster.Topic(partitions: 2);
        cluster.Send(topic, "0", 0);
        cluster.Send(topic, "1", 1);
        MoveAPartition(cluster.Address, topic, _group, MockCluster.ShortSession);
    }

    /// <summary>Settles one message from each of two partitions after another consumer has taken one of them.</summary>
    internal static void MoveAPartition(string address, string topic, string group, Dictionary<string, string> settings)
    {
        using var other = MockCluster.Consumer(address, group, settings);
        var messages = new Variable<BrokerMessage[]>("messages");
        var results = new Dictionary<int, string>();
        Activity Settle(int index) => new TryCatch
        {
            Try = new Sequence { Activities = { Acknowledge(messages, index), new Step(() => results[index] = "settled") } },
            Catches = { new Catch<BrokerException> { Action = new() { Handler = new Step(() => results[index] = "refused") } } }
        };
        BrokerMessage[] received = [];
        var scope = Scope(address, group, new Sequence
        {
            Variables = { messages },
            Activities =
            {
                ReceiveAll(topic, messages, 2), new Read<BrokerMessage[]>(messages, value => received = value),
                new Step(() =>
                {
                    Assert.Equal(2, received.Length);
                    other.Subscribe(topic);
                    for (var clock = Stopwatch.StartNew(); other.Assignment.Count == 0 && clock.Elapsed < Job.Limit;)
                        other.Consume(TimeSpan.FromMilliseconds(100));
                }),
                Settle(0), Settle(1)
            }
        });
        scope.ClientSettings = new InArgument<Dictionary<string, string>>(_ => settings);
        WorkflowInvoker.Invoke(scope, TimeSpan.FromMinutes(2));

        var moved = Assert.Single(other.Assignment).Partition.Value;
        for (var i = 0; i < 2; i++)
        {
            // The body names the partition. A stale commit would move the group past an open message.
            var partition = int.Parse(received[i].Text);
            Assert.Equal(partition == moved ? "refused" : "settled", results[i]);
            Assert.Equal(partition == moved ? null : 1, MockCluster.Committed(address, group, topic, partition));
        }
    }

    [Fact]
    public async Task AConsumerWithoutAPartitionReceivesNothing()
    {
        var topic = Topic("a");
        using var owner = MockCluster.Consumer(cluster.Address, _group);
        owner.Subscribe(topic);
        Assert.NotNull(owner.Consume(TimeSpan.FromSeconds(20)));
        using var stop = new CancellationTokenSource();
        var polling = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested) owner.Consume(TimeSpan.FromMilliseconds(100));
        });
        Run(messages => [Receive(topic, messages, seconds: 1), Bodies(messages)]);
        stop.Cancel();
        await polling;
    }

    [Fact]
    public void AReceiveCanBeRepeatedAfterTheTopicWasMissing()
    {
        var topic = "missing-" + Guid.NewGuid().ToString("N");
        var clock = Stopwatch.StartNew();
        Run(messages =>
        [
            Expect(Receive(topic, messages), error =>
            {
                Assert.Equal("UnknownTopicOrPart", error.Code);
                Assert.InRange(clock.Elapsed.TotalSeconds, 0, 10);
                Assert.DoesNotContain(topic, error.ToString());
                cluster.Create(topic);
                cluster.Send(topic, "a");
            }),
            Receive(topic, messages), Bodies(messages, "a")
        ]);
    }

    [Fact]
    public void AFailedReceiveGivesBackTheOpenMessagesOfAnEarlierOne()
    {
        const short fetch = 1;
        var topic = Topic("a");
        Run(messages =>
        [
            Receive(topic, messages),
            new Step(() => cluster.Fail(fetch, ErrorCode.TopicAuthorizationFailed, ErrorCode.TopicAuthorizationFailed)),
            Expect(Receive(topic, messages), error => Assert.Equal("TopicAuthorizationFailed", error.Code)),
            Expect(Acknowledge(messages, 0), error => Assert.Equal("PartitionRevoked", error.Code)),
            Receive(topic, messages), Bodies(messages, "a"), Acknowledge(messages, 0)
        ]);
        Assert.Equal(1, cluster.Committed(_group, topic));
    }

    /// <summary>Runs a job while new messages arrive all the time.</summary>
    private async Task RunDuringAFlow(string topic, KafkaConnection scope)
    {
        // Otherwise the simulation answers only twice a second.
        var settings = new Dictionary<string, string>(MockCluster.ShortSession) { ["fetch.wait.max.ms"] = "10" };
        scope.ClientSettings = new InArgument<Dictionary<string, string>>(_ => settings);
        var job = new Job(scope).Start();
        while (!job.Finished.IsCompleted)
        {
            cluster.Send(topic, "new");
            await Task.WhenAny(job.Finished, Task.Delay(50));
        }
        Assert.Equal((ActivityInstanceState.Closed, null), (await job.Finished, job.Error));
    }

    [Fact]
    public async Task ASteadyFlowDoesNotDelayAReceive()
    {
        var topic = cluster.Topic();
        var clock = new Stopwatch();
        await RunDuringAFlow(topic, Scope(messages =>
        [
            // Joining takes a moment.
            Receive(topic, messages, 1), new Step(clock.Start), Receive(topic, messages, 1000, 30), new Step(clock.Stop)
        ]));
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 10);
    }

    [Fact]
    public async Task ANewGroupCanSkipOlderMessages()
    {
        const short offsetCommit = 8;
        var topic = Topic("old");
        long? start = null;
        var scope = Scope(messages =>
        [
            Receive(topic, messages, 1, 20), new Step(() => start = cluster.Committed(_group, topic)), Bodies(messages, "new")
        ]);
        scope.StartPosition = KafkaStartPosition.Latest;
        // Rebalances can delay the stored start. No message may reach the workflow before that.
        cluster.Fail(offsetCommit, Enumerable.Repeat(ErrorCode.RebalanceInProgress, 20).ToArray());
        await RunDuringAFlow(topic, scope);
        Assert.InRange(start ?? 0, 1, long.MaxValue);
    }

    [Fact]
    public void AGroupThatStartsAtTheEndMissesNothingAfterItsFirstJob()
    {
        var topic = cluster.Topic(partitions: 2);
        cluster.Send(topic, "old");
        void Receives(params string[] expected) => Run(messages =>
        [
            ReceiveAll(topic, messages, expected.Length, expected.Length == 0 ? 1 : 10),
            new Read<BrokerMessage[]>(messages, received => Assert.Equal(expected, received.Select(message => message.Text).Order()))
        ], KafkaStartPosition.Latest);
        Receives();
        Assert.Equal((1, 0), (cluster.Committed(_group, topic, 0), cluster.Committed(_group, topic, 1)));
        // They arrive while no job runs, one of them in a partition that was empty until now.
        cluster.Send(topic, "a");
        cluster.Send(topic, "b", 1);
        Receives("a", "b");
        // Nothing was acknowledged.
        Receives("a", "b");
    }

    [Theory]
    [InlineData(9, 1)] // Read the stored position.
    [InlineData(2, 2)] // Find the end of the partition. The client asks for the beginning as well.
    [InlineData(8, 1)] // Store the end as the start.
    public void AnUnknownStartIsAnErrorAndNotAnEmptyTopic(short request, int times)
    {
        var topic = Topic("old");
        Run(messages =>
        [
            new Step(() => cluster.Fail(request, Enumerable.Repeat(ErrorCode.GroupAuthorizationFailed, times).ToArray())),
            Expect(Receive(topic, messages), error =>
                Assert.Equal("Kafka could not receive messages. Code: GroupAuthorizationFailed.", error.Message)),
            Receive(topic, messages, seconds: 1), Bodies(messages)
        ], KafkaStartPosition.Latest);
        Assert.Equal(1, cluster.Committed(_group, topic));
    }

    [Theory]
    [InlineData(KafkaStartPosition.Earliest)]
    [InlineData(KafkaStartPosition.Latest)]
    public void AGroupWhosePositionHasExpiredContinuesWithTheOldestMessage(KafkaStartPosition start)
    {
        var topic = Topic("a", "b", "c");
        Run(messages => [Receive(topic, messages, 1), Acknowledge(messages, 0)]);
        // The next message is gone. Only the first run of a group may skip those after it.
        cluster.DeleteBefore(topic, 2);
        Run(messages => [Receive(topic, messages), Bodies(messages, "c")], start);
    }

    [Fact]
    public async Task CancellationLeavesTheGroupAndClosesTheConnection()
    {
        const short leaveGroup = 13;
        var topic = Topic("a");
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Otherwise the group would wait for the session to expire before the next job gets the partition.
        Assert.Equal(1, await cluster.CountAsync(leaveGroup, async () =>
        {
            var job = new Job(Scope(messages =>
                [Receive(topic, messages), new Step(joined.SetResult), Receive(topic, messages, 10, 3600)])).Start();
            await joined.Task.WaitAsync(Job.Limit);
            var clock = Stopwatch.StartNew();
            job.App.Cancel(Job.Limit);
            Assert.Equal(ActivityInstanceState.Canceled, await job.Finished);
            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 4);
        }));
    }

    /// <summary>A cluster of its own that stops answering when the test says so.</summary>
    private static KafkaOptions Patient(MockCluster silent, double timeout) =>
        Options(silent.Address, "robots", new() { ["heartbeat.interval.ms"] = "200" }) with { Timeout = TimeSpan.FromSeconds(timeout) };

    // The call may block its thread. A regression then fails the test and does not hang it.
    private static Task Within(Func<Task> call) => Task.Run(call).WaitAsync(TimeSpan.FromSeconds(20));

    private static Task End(KafkaConsumer consumer) => Within(() =>
    {
        consumer.Dispose();
        return Task.CompletedTask;
    });

    [Fact]
    public async Task AnAcknowledgementEndsWithTheTimeLimitAndCanBeRepeated()
    {
        using var silent = new MockCluster();
        var topic = silent.Topic();
        silent.Send(topic, "a");
        // The limit is half of a short timeout.
        var consumer = new KafkaConsumer(topic, Patient(silent, 4));
        var delivery = consumer.Receive(1, TimeSpan.FromSeconds(30), default).Single();
        silent.Delay(TimeSpan.FromMinutes(1));
        var clock = Stopwatch.StartNew();
        var error = await Assert.ThrowsAsync<BrokerException>(() => Within(() => consumer.AcknowledgeAsync(delivery, default)));
        Assert.Equal("Kafka could not commit the offset in time. Code: Local_TimedOut.", error.Message);
        // The second attempt waits for the first commit.
        await Assert.ThrowsAsync<BrokerException>(() => Within(() => consumer.AcknowledgeAsync(delivery, default)));
        Assert.InRange(clock.Elapsed.TotalSeconds, 3.9, double.MaxValue);
        silent.Delay(TimeSpan.Zero);
        await Within(() => consumer.AcknowledgeAsync(delivery, default));
        Assert.Equal(1, silent.Committed("robots", topic));
        await End(consumer);
    }

    [Fact]
    public async Task ACancellationAndTheEndDoNotWaitForACommit()
    {
        using var silent = new MockCluster();
        var topic = silent.Topic();
        silent.Send(topic, "a");
        var consumer = new KafkaConsumer(topic, Patient(silent, 60));
        var delivery = consumer.Receive(1, TimeSpan.FromSeconds(30), default).Single();
        silent.Delay(TimeSpan.FromMinutes(1));
        using var stop = new CancellationTokenSource();
        stop.CancelAfter(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Within(() => consumer.AcknowledgeAsync(delivery, stop.Token)));
        var acknowledging = Within(() => consumer.AcknowledgeAsync(delivery, default));
        await End(consumer);
        // It ends with the consumer, or it starts too late.
        Assert.NotNull(await Record.ExceptionAsync(() => acknowledging));
        // The commit still needs the client and closes it at its own end.
        Assert.False(consumer.Closed.IsCompleted);
        Assert.Equal("PartitionRevoked", (await Assert.ThrowsAsync<BrokerException>(() => consumer.AcknowledgeAsync(delivery, default))).Code);
        silent.Delay(TimeSpan.Zero);
        await consumer.Closed.WaitAsync(Job.Limit);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStartPositionThatIsNotStoredHoldsUpNeitherACancellationNorTheEnd(bool limit)
    {
        const short offsetCommit = 8;
        using var silent = new MockCluster();
        var topic = silent.Topic();
        // The consumer repeats the commit until the cluster falls silent.
        silent.Fail(offsetCommit, Enumerable.Repeat(ErrorCode.RebalanceInProgress, 10_000).ToArray());
        var consumer = new KafkaConsumer(topic, Patient(silent, limit ? 10 : 60) with { StartPosition = KafkaStartPosition.Latest });
        using var stop = new CancellationTokenSource();
        var receiving = Task.Run(() => consumer.Receive(1, TimeSpan.FromMinutes(1), stop.Token));
        await silent.WaitForAsync(offsetCommit);
        silent.Delay(TimeSpan.FromMinutes(1));
        // From now on every commit hangs.
        await Task.Delay(2000);
        if (limit)
        {
            var error = await Assert.ThrowsAsync<BrokerException>(() => receiving.WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.Equal("Kafka could not store the start position in time. Code: Local_TimedOut.", error.Message);
        }
        stop.Cancel();
        if (!limit) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Within(() => receiving));
        await End(consumer);
        Assert.False(consumer.Closed.IsCompleted);
        silent.Delay(TimeSpan.Zero);
        await consumer.Closed.WaitAsync(Job.Limit);
    }

    [Fact]
    public async Task AStartPositionIsStoredByALaterReceive()
    {
        const short offsetCommit = 8;
        using var silent = new MockCluster();
        var topic = silent.Topic();
        silent.Send(topic, "old");
        silent.Fail(offsetCommit, Enumerable.Repeat(ErrorCode.RebalanceInProgress, 10).ToArray());
        var consumer = new KafkaConsumer(topic, Patient(silent, 60) with { StartPosition = KafkaStartPosition.Latest });
        using var stop = new CancellationTokenSource();
        var receiving = Task.Run(() => consumer.Receive(1, TimeSpan.FromMinutes(1), stop.Token));
        await silent.WaitForAsync(offsetCommit);
        silent.Delay(TimeSpan.FromMinutes(1));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Within(() => receiving));
        silent.Delay(TimeSpan.Zero);
        Assert.Empty(consumer.Receive(1, TimeSpan.FromSeconds(1), default));
        Assert.Equal(1, silent.Committed("robots", topic));
        await End(consumer);
    }

    [Fact]
    public async Task TheEndDoesNotWaitForTheLookupOfAStart()
    {
        const short listOffsets = 2;
        using var silent = new MockCluster();
        // The consumer asks for one partition after the other, so there are always more questions.
        var topic = silent.Topic(partitions: 40);
        silent.Delay(TimeSpan.FromMilliseconds(200));
        var consumer = new KafkaConsumer(topic, Patient(silent, 60) with { StartPosition = KafkaStartPosition.Latest });
        using var stop = new CancellationTokenSource();
        var receiving = Task.Run(() => consumer.Receive(1, TimeSpan.FromMinutes(1), stop.Token));
        await silent.WaitForAsync(listOffsets);
        silent.Delay(TimeSpan.FromMinutes(1));
        stop.Cancel();
        await End(consumer);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Within(() => receiving));
        silent.Delay(TimeSpan.Zero);
        await consumer.Closed.WaitAsync(Job.Limit);
    }

    private static KafkaOptions Options(string address, string group, Dictionary<string, string> settings) =>
        new(new() { BootstrapServers = address }, settings, group, KafkaStartPosition.Earliest, null, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1));

    [Fact]
    public void ACanceledReceiveKeepsItsMessagesForTheNextOne()
    {
        var topic = Topic("first");
        using var consumer = new KafkaConsumer(topic, Options(cluster.Address, _group, MockCluster.ShortSession));
        var received = Texts(consumer.Receive(1, TimeSpan.FromSeconds(10), default)).ToList();
        var sent = Enumerable.Range(0, 20).Select(i => $"{i}").ToArray();
        foreach (var body in sent)
        {
            cluster.Send(topic, body);
            // A receive waits a moment for more messages, so most of these cancellations come while it holds some.
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            try { received.AddRange(Texts(consumer.Receive(100, TimeSpan.FromMinutes(1), stop.Token))); }
            catch (OperationCanceledException) { }
        }
        while (received.Count <= sent.Length && consumer.Receive(100, TimeSpan.FromSeconds(10), default) is { Length: > 0 } rest)
            received.AddRange(Texts(rest));
        // The client fetches nothing twice. A commit for a later message would skip a lost one.
        Assert.Equal(sent.Prepend("first"), received);

        static IEnumerable<string?> Texts(KafkaDelivery[] deliveries) => deliveries.Select(item => item.Message.Text);
    }

    [Theory]
    [InlineData(KafkaStartPosition.Earliest)]
    [InlineData(KafkaStartPosition.Latest)]
    public Task ClosingDuringARebalanceTakesABoundedTime(KafkaStartPosition start) =>
        CloseDuringRebalances(cluster.Address, cluster.Topic(partitions: 4), MockCluster.ShortSession, start);

    /// <summary>Four consumers join and leave one group at different times. The client's own Close can block for good here.</summary>
    internal static async Task CloseDuringRebalances(string address, string topic, Dictionary<string, string> settings, KafkaStartPosition start)
    {
        var options = Options(address, "group-" + topic, settings) with { StartPosition = start };
        var slowest = TimeSpan.Zero;
        await Task.WhenAll(Enumerable.Range(0, 4).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 6; i++)
            {
                var consumer = new KafkaConsumer(topic, options);
                using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(150 * (worker + i + 1)));
                try { consumer.Receive(1, TimeSpan.FromMinutes(1), stop.Token); }
                catch (OperationCanceledException) { }
                var clock = Stopwatch.StartNew();
                consumer.Dispose();
                lock (options) if (clock.Elapsed > slowest) slowest = clock.Elapsed;
            }
        }))).WaitAsync(Job.Limit);
        // The core stops waiting after five seconds.
        Assert.InRange(slowest.TotalSeconds, 0, 4);
    }

    [Fact]
    public void AMessageFromAnotherClientIsMappedWithoutLoss()
    {
        var topic = cluster.Topic();
        var trace = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";
        cluster.Send(topic, new Message<byte[], byte[]>
        {
            Key = "customer-1"u8.ToArray(), Value = "{\"id\":1}"u8.ToArray(),
            Headers = new()
            {
                { "attempt", "1"u8.ToArray() }, { "attempt", "2"u8.ToArray() }, { "traceparent", System.Text.Encoding.ASCII.GetBytes(trace) },
                { "message-id", "id-1"u8.ToArray() }, { "correlation-id", "order-1"u8.ToArray() }, { "content-type", "application/json"u8.ToArray() }
            }
        });
        // A deletion marker in a compacted topic has a key but no value.
        cluster.Send(topic, new Message<byte[], byte[]> { Key = "customer-2"u8.ToArray(), Value = null!, Headers = new() { { "empty", null } } });
        Run(messages =>
        [
            Receive(topic, messages),
            new Read<BrokerMessage[]>(messages, received =>
            {
                var (first, second) = (received[0], received[1]);
                Assert.Equal((topic, "id-1", "order-1", "customer-1", "application/json"),
                    (first.Source, first.MessageId, first.CorrelationId, first.Key, first.ContentType));
                Assert.Equal(1, (int)first.ReadJson()!["id"]!);
                Assert.Equal(("2", trace), (first.Headers["attempt"], first.Headers["traceparent"]));
                Assert.Null(first.DeliveryCount);
                Assert.False(first.Redelivered);
                // Without an ID, the position is a stable reference for the same message.
                Assert.Equal(($"{topic}/0/1", "customer-2", ""), (second.MessageId, second.Key, second.Text));
                Assert.Equal("", second.Headers["empty"]);
                Assert.Null(second.CorrelationId);
            })
        ]);
    }
}
