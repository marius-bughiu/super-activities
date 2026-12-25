using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Confluent.Kafka;

namespace Super.Messaging.Kafka.Activities.Tests;

/// <summary>
/// librdkafka's built-in broker simulation on a local port. It has no TLS, sign-in or topic administration.
/// The container tests cover a real broker.
/// </summary>
public sealed class MockCluster : IDisposable
{
    /// <summary>The simulation holds a group for one session after a member has left. A real broker does not.</summary>
    internal static readonly Dictionary<string, string> ShortSession = new()
    {
        ["session.timeout.ms"] = "1000", ["heartbeat.interval.ms"] = "200"
    };

    private const string Native = "librdkafka";
    private readonly IProducer<byte[], byte[]> _owner;
    private readonly IntPtr _cluster;

    // On Linux the client can fall back to a variant. Use the library that it loaded.
    static MockCluster() => NativeLibrary.SetDllImportResolver(typeof(MockCluster).Assembly, (name, _, _) =>
        NativeLibrary.TryLoad(name, typeof(Library).Assembly, null, out var handle) ||
        NativeLibrary.TryLoad("centos8-" + name, typeof(Library).Assembly, null, out handle) ? handle : IntPtr.Zero);

    public MockCluster()
    {
        var config = new ProducerConfig();
        config.Set("test.mock.num.brokers", "1");
        _owner = new ProducerBuilder<byte[], byte[]>(config).SetLogHandler((_, _) => { }).Build();
        var client = (SafeHandle)typeof(Handle).GetProperty("LibrdkafkaHandle", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(_owner.Handle)!;
        _cluster = rd_kafka_handle_mock_cluster(client.DangerousGetHandle());
        Address = Marshal.PtrToStringUTF8(rd_kafka_mock_cluster_bootstraps(_cluster))!;
        // Real brokers wait three seconds for more members before the first assignment.
        rd_kafka_mock_group_initial_rebalance_delay_ms(_cluster, 0);
    }

    internal string Address { get; }

    internal string Topic(int partitions = 1)
    {
        var name = "orders-" + Guid.NewGuid().ToString("N");
        Create(name, partitions);
        return name;
    }

    internal void Create(string topic, int partitions = 1) =>
        Assert(rd_kafka_mock_topic_create(_cluster, topic, partitions, 1));

    /// <summary>Reports a topic as missing. Otherwise the simulation creates every topic that a producer names.</summary>
    internal void Hide(string topic) => rd_kafka_mock_topic_set_error(_cluster, topic, (int)ErrorCode.UnknownTopicOrPart);

    internal void Show(string topic) => rd_kafka_mock_topic_set_error(_cluster, topic, (int)ErrorCode.NoError);

    /// <summary>Removes the oldest messages, as the retention time does.</summary>
    internal void DeleteBefore(string topic, long offset) =>
        Assert(rd_kafka_mock_partition_delete_records(_cluster, topic, 0, offset));

    /// <summary>Lets the next requests of one kind fail. The kinds are in the Kafka protocol guide.</summary>
    internal void Fail(short request, params ErrorCode[] errors) =>
        rd_kafka_mock_push_request_errors_array(_cluster, request, errors.Length, errors.Select(error => (int)error).ToArray());

    /// <summary>Holds back every answer for this long, also those that are already on their way.</summary>
    internal void Delay(TimeSpan delay) => Assert(rd_kafka_mock_broker_set_rtt(_cluster, -1, (int)delay.TotalMilliseconds));

    /// <summary>Counts the requests of one kind that arrive while an action runs.</summary>
    internal async Task<int> CountAsync(short request, Func<Task> action)
    {
        rd_kafka_mock_start_request_tracking(_cluster);
        await action();
        var found = Count(request);
        rd_kafka_mock_stop_request_tracking(_cluster);
        return found;
    }

    private int Count(short request)
    {
        var requests = rd_kafka_mock_get_requests(_cluster, out var count);
        var found = Enumerable.Range(0, (int)count).Count(i =>
            rd_kafka_mock_request_api_key(Marshal.ReadIntPtr(requests, i * IntPtr.Size)) == request);
        rd_kafka_mock_request_destroy_array(requests, count);
        return found;
    }

    /// <summary>Waits until a request of one kind arrives.</summary>
    internal async Task WaitForAsync(short request)
    {
        rd_kafka_mock_start_request_tracking(_cluster);
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); Count(request) == 0; await Task.Delay(20))
            if (clock.Elapsed > TimeSpan.FromMinutes(1)) throw new TimeoutException($"No request {request} arrived.");
        rd_kafka_mock_stop_request_tracking(_cluster);
    }

    internal void Send(string topic, string body, int partition = 0) =>
        Send(topic, new Message<byte[], byte[]> { Key = null!, Value = Encoding.UTF8.GetBytes(body) }, partition);

    internal void Send(string topic, Message<byte[], byte[]> message, int partition = 0) =>
        _owner.ProduceAsync(new TopicPartition(topic, partition), message).Wait(TimeSpan.FromSeconds(10));

    /// <summary>The position that a group has stored. Null means that it has not acknowledged anything.</summary>
    internal long? Committed(string group, string topic, int partition = 0) => Committed(Address, group, topic, partition);

    internal static long? Committed(string address, string group, string topic, int partition = 0)
    {
        using var reader = Consumer(address, group);
        var offset = reader.Committed([new(topic, partition)], TimeSpan.FromSeconds(10)).Single().Offset;
        return offset == Offset.Unset ? null : offset.Value;
    }

    internal static IConsumer<byte[], byte[]> Consumer(string address, string group, Dictionary<string, string>? settings = null) =>
        new ConsumerBuilder<byte[], byte[]>(new ConsumerConfig(new Dictionary<string, string>(settings ?? ShortSession))
        {
            BootstrapServers = address, GroupId = group, EnableAutoCommit = false,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            PartitionAssignmentStrategy = PartitionAssignmentStrategy.CooperativeSticky
        }).SetLogHandler((_, _) => { }).Build();

    /// <summary>Reads a topic from the start without a group.</summary>
    internal static ConsumeResult<byte[], byte[]>[] ReadAll(string address, string topic, int partition = 0)
    {
        using var reader = Consumer(address, "reader");
        reader.Assign(new TopicPartitionOffset(topic, partition, Offset.Beginning));
        var end = reader.QueryWatermarkOffsets(new(topic, partition), TimeSpan.FromSeconds(10)).High;
        var results = new List<ConsumeResult<byte[], byte[]>>();
        while (results.Count == 0 ? end > 0 : results[^1].Offset + 1 < end)
            results.Add(reader.Consume(TimeSpan.FromSeconds(10)) ?? throw new TimeoutException());
        return results.ToArray();
    }

    public void Dispose() => _owner.Dispose();

    private static void Assert(int code)
    {
        if (code != 0) throw new KafkaException((ErrorCode)code);
    }

    [DllImport(Native)] private static extern IntPtr rd_kafka_handle_mock_cluster(IntPtr client);
    [DllImport(Native)] private static extern IntPtr rd_kafka_mock_cluster_bootstraps(IntPtr cluster);
    [DllImport(Native)] private static extern void rd_kafka_mock_group_initial_rebalance_delay_ms(IntPtr cluster, int delay);
    [DllImport(Native)] private static extern int rd_kafka_mock_topic_create(IntPtr cluster,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string topic, int partitions, int replicas);
    [DllImport(Native)] private static extern void rd_kafka_mock_topic_set_error(IntPtr cluster,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string topic, int error);
    [DllImport(Native)] private static extern int rd_kafka_mock_partition_delete_records(IntPtr cluster,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string topic, int partition, long offset);
    [DllImport(Native)] private static extern int rd_kafka_mock_broker_set_rtt(IntPtr cluster, int broker, int milliseconds);
    [DllImport(Native)] private static extern void rd_kafka_mock_start_request_tracking(IntPtr cluster);
    [DllImport(Native)] private static extern void rd_kafka_mock_stop_request_tracking(IntPtr cluster);
    [DllImport(Native)] private static extern IntPtr rd_kafka_mock_get_requests(IntPtr cluster, out nint count);
    [DllImport(Native)] private static extern short rd_kafka_mock_request_api_key(IntPtr request);
    [DllImport(Native)] private static extern void rd_kafka_mock_request_destroy_array(IntPtr requests, nint count);
    [DllImport(Native)] private static extern void rd_kafka_mock_push_request_errors_array(IntPtr cluster, short request,
        nint count, int[] errors);
}
