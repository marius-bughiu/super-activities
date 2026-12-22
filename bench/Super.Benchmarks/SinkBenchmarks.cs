using BenchmarkDotNet.Attributes;
using Super.Extensions;

namespace Super.Benchmarks;

[MemoryDiagnoser]
public class SinkBenchmarks
{
    // IterationSetup forces one invocation per iteration. Amortize the clock and
    // count a single producer call, including construction of its immutable event.
    private const int Operations = 8192;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private PausedSink _sink = null!;
    private SinkPipeline _pipeline = null!;
    private int _accepted;

    [Params(false, true)]
    public bool Full { get; set; }

    [GlobalSetup]
    public void Preflight()
    {
        Prepare();
        Enqueue();
        Verify();
    }

    [IterationSetup]
    public void Prepare()
    {
        _accepted = 0;
        _sink = new PausedSink();
        _pipeline = new SinkPipeline(_sink, new SinkOptions
        {
            Capacity = Operations,
            BatchSize = 64,
            BatchDelay = TimeSpan.FromMilliseconds(1),
            DrainTimeout = Timeout,
            MaxRetries = 0,
        });

        // Park the sole reader on a real export. Timing starts with an empty
        // or full queue regardless of thread scheduling or exporter speed.
        var probe = new SinkEvent("probe");
        try
        {
            if (!_pipeline.TryEnqueue(probe) || !_sink.Started.Task.Wait(Timeout))
                throw new InvalidOperationException("The sink did not start its first export.");
            if (Full)
                for (int i = 0; i < Operations; i++)
                    if (!_pipeline.TryEnqueue(probe))
                        throw new InvalidOperationException("Could not fill the sink queue to capacity.");
        }
        catch
        {
            _sink.Resume.TrySetResult();
            _pipeline.Dispose();
            throw;
        }
    }

    [Benchmark(OperationsPerInvoke = Operations)]
    public void Enqueue()
    {
        int accepted = 0;
        for (int i = 0; i < Operations; i++)
            if (_pipeline.TryEnqueue(new SinkEvent("sample"))) accepted++;
        _accepted = accepted;
    }

    [IterationCleanup]
    public void Verify()
    {
        using var pipeline = _pipeline;
        _sink.Resume.TrySetResult();
        // Either setup or the measured producer fills all slots. Only the first
        // probe sat outside the channel, so each case must deliver exactly N + 1.
        if (!pipeline.Flush() || _accepted != (Full ? 0 : Operations) ||
            pipeline.DroppedCount != (Full ? Operations : 0) || pipeline.AcceptedCount != Operations + 1 ||
            pipeline.ExportedCount != Operations + 1 || _sink.Received != Operations + 1)
            throw new InvalidOperationException("Unexpected sink admission, drop or delivery counts.");
    }

    private sealed class PausedSink : ISink
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Received;

        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            Received += batch.Count;
            Started.TrySetResult();
            return new ValueTask(Resume.Task.WaitAsync(cancellationToken));
        }
    }
}
