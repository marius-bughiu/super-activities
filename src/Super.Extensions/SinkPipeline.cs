using ActivityContext = System.Activities.ActivityContext;
using System.Diagnostics;
using System.Threading.Channels;

namespace Super.Extensions;

/// <summary>
/// Bounded, ordered delivery for one sink. Producers never wait for capacity or call the sink.
/// A dedicated worker isolates synchronous exporters from the workflow and the thread pool.
/// </summary>
public sealed class SinkPipeline : IDisposable
{
    // The same event instance can be submitted by several runs to one shared pipeline.
    private readonly record struct Submission(SinkEvent Item, SinkDiagnostics.Counters? Counters);
    // The positions of the events that did not arrive. Without a result, none of the batch did.
    private static readonly Task<IReadOnlySet<int>> Delivered = Task.FromResult<IReadOnlySet<int>>(new HashSet<int>()),
        Failed = Task.FromCanceled<IReadOnlySet<int>>(new(canceled: true));

    /// <summary>A batch of an IConfirmingSink without a result, or a row of batches that have theirs and wait for an earlier one.</summary>
    private sealed class Unsettled(long first, int count, SinkDiagnostics.Counters?[]? owners)
    {
        /// <summary>The number of its first event.</summary>
        internal long First => first;
        internal long Count { get; set; } = count;
        internal SinkDiagnostics.Counters?[]? Owners { get; set; } = owners;
        internal bool Done { get; set; }
    }

    /// <summary>One limit for all queues that a thread flushes and disposes at the end of a run or an unload.</summary>
    private sealed class SharedLimit(SharedLimit? outer, TimeSpan limit)
    {
        private readonly long _start = outer?._start ?? Environment.TickCount64;
        private readonly Dictionary<SinkPipeline, (long Start, long Through)> _requests =
            outer?._requests ?? new(ReferenceEqualityComparer.Instance);
        // How long the thread has waited so far, in milliseconds.
        private readonly Dictionary<object, long> _waited = outer?._waited ?? new(ReferenceEqualityComparer.Instance);
        // How long it may have waited when the waits for the earlier events end.
        private readonly Dictionary<object, long> _half = outer?._half ?? new(ReferenceEqualityComparer.Instance);

        /// <summary>Tick count of the end, or the largest number without one.</summary>
        internal long End { get; } = Math.Min(outer?.End ?? long.MaxValue,
            limit == Timeout.InfiniteTimeSpan ? long.MaxValue : Environment.TickCount64 + (long)limit.TotalMilliseconds);

        // The timeouts of stuck sinks must not add up, so a queue that is still busy with an earlier request gets no
        // new time. One that has finished it is not stuck, and its later events do not suffer from the others. But they
        // only get what is left of its own time, so the end of a run waits for no sink longer than its timeout.
        internal long StartOf(SinkPipeline queue, long now)
        {
            // With nothing left to send, only the cleanup of the sink follows. All of them share one time for that.
            if (queue._processed >= queue._accepted) return _start;
            if (!_requests.TryGetValue(queue, out var request) || queue._processed >= request.Through)
                _requests[queue] = request = (now - _waited.GetValueOrDefault(queue.Budget), queue._accepted);
            return request.Start;
        }

        /// <summary>The end of a wait for earlier events, which leaves half of the time for the last ones.</summary>
        internal long HalfOf(SinkPipeline queue, long now, long end)
        {
            long waited = _waited.GetValueOrDefault(queue.Budget);
            // All queues with this budget stop at the same time. A new half for each of them would leave ever less.
            if (!_half.TryGetValue(queue.Budget, out long half)) _half[queue.Budget] = half = waited + Math.Max(0, end - now) / 2;
            return Math.Min(end, now + half - waited);
        }

        internal void Add(SinkPipeline queue, long waited) => _waited[queue.Budget] = _waited.GetValueOrDefault(queue.Budget) + waited;
    }

    [ThreadStatic] private static SharedLimit? _limit;

    private readonly ISink _sink;
    private readonly SinkOptions _options;
    private readonly string _name;
    private readonly int _batchSize;
    private readonly Channel<Submission> _channel;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _gate = new();
    private readonly SinkShutdown _shutdown;
    private readonly Action<string, TraceEventType>? _log;
    private long _accepted, _dropped, _exported, _failed, _retries;
    private long _processed, _flushThrough, _flushStarted, _timedOutThrough = -1, _stalledThrough;
    // The worker has taken the first events up to _taken and knows the result of those up to _processed.
    private readonly LinkedList<Unsettled> _unsettled = new();
    private long _taken;
    // The results of the events that a caller waits for. Events are numbered from one in the order of admission.
    private readonly Dictionary<long, bool?> _receipts = new();
    // Tick counts at which the callers stop waiting, and the latest one that the sink knows.
    private readonly List<long> _waits = [];
    private long _told;
    private bool _running, _closing;
    private int _reportedDeferredDrop;
    // The runs that own the events of the batch in flight, by position. Only the worker uses it.
    private SinkDiagnostics.Counters?[]? _owners;

    /// <summary>
    /// Take ownership of a destination. Its IDisposable.Dispose runs after its last export,
    /// even if a caller stops waiting. Use separate instances for separate runs or destinations.
    /// </summary>
    public SinkPipeline(ISink sink, SinkOptions? options = null)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _options = options ?? new();
        _options.Validate();
        _name = _options.DiagnosticName ?? SinkOptions.DefaultName(sink);
        // Include activated sinks in startup diagnostics before their first submission.
        // A shared pipeline resolves its current producer again on every call.
        (RuntimeScope.Settings as RunConfiguration)?.Health.Sinks.Register(_name);
        _batchSize = Math.Min(_options.Capacity, _options.BatchSize);
        if (_options.ReportShutdownTimeout) _log = SuperExtensions.CaptureLogger("SUPER-D019");
        _channel = Channel.CreateBounded<Submission>(new BoundedChannelOptions(_options.Capacity + _options.Reserved)
        {
            SingleReader = true,
            // DropWrite reports success even when the item is discarded. TryWrite in Wait
            // mode immediately returns false, making the counter match the caller's result.
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false,
        });
        _shutdown = SinkShutdown.For(sink);
        _shutdown.Register(this);
    }

    /// <summary>Number of events admitted, including any queued or in flight.</summary>
    public long AcceptedCount => Interlocked.Read(ref _accepted);
    /// <summary>Events rejected by redaction, a full queue or shutdown.</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);
    /// <summary>Events in batches for which the sink returned successfully.</summary>
    public long ExportedCount => Interlocked.Read(ref _exported);
    /// <summary>Events in batches for which the sink failed after retry or cancellation.</summary>
    public long FailedCount => Interlocked.Read(ref _failed);
    /// <summary>Number of extra batch export attempts made.</summary>
    public long RetryCount => Interlocked.Read(ref _retries);
    /// <summary>Whether shutdown has stopped admission, including during load-context teardown.</summary>
    public bool IsClosing => Volatile.Read(ref _closing);
    /// <summary>
    /// Completes after the last export and sink cleanup. A stuck sink can outlive a bounded Dispose.
    /// </summary>
    public Task Completion => _completion.Task;
    internal TimeSpan DrainTimeout => _options.DrainTimeout;
    /// <summary>Queues with the same object and timeout share this time at the end of a run. Each one has its own by default.</summary>
    internal object Budget { get; set; } = new();

    /// <summary>
    /// Submit an automatic event to the run's selection policy during a synchronous terminal
    /// activity callback. True includes pending and filtered submissions. Outside those callbacks,
    /// try to append immediately. Only actual queue admissions increase <see cref="AcceptedCount"/>.
    /// </summary>
    public bool TryEnqueue(SinkEvent item) => Submit(item, null);

    // As for EnqueueAndFlush, the callback receives the instance that the sink will see.
    internal bool Submit(SinkEvent item, Action<SinkEvent>? onPrepared)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Prepare(item) is not { } safe) return false;
        onPrepared?.Invoke(safe.Item);
        if (RuntimeScope.Terminal is { } terminal && !IsClosing)
            return RuntimeScope.Dispatcher!.Stage(terminal, this, safe.Item, onPrepared);
        return AdmitPrepared(safe);
    }

    /// <summary>
    /// Submit an explicit event immediately, even inside another workflow's terminal callback.
    /// Pass the sending activity's context to apply its own run policy in a nested invocation.
    /// </summary>
    public bool TryEnqueueExplicit(SinkEvent item, ActivityContext? context = null) =>
        SubmitExplicit(item, context, null);

    internal bool SubmitExplicit(SinkEvent item, ActivityContext? context, Action<SinkEvent>? onPrepared)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Prepare(item, context) is not { } safe) return false;
        onPrepared?.Invoke(safe.Item);
        return AdmitPrepared(safe);
    }

    // For a producer that filters each value itself and owns the names of the event and its fields.
    internal bool TryEnqueuePrepared(SinkEvent item) => Prepare(item, filtered: true) is { } safe && AdmitPrepared(safe);

    /// <summary>As <see cref="TryEnqueuePrepared"/>, and keep the result of this event for <see cref="AwaitReceipt"/>.</summary>
    /// <returns>The number of the event, or null if the queue did not accept it.</returns>
    internal long? TryEnqueueForReceipt(SinkEvent item)
    {
        if (Prepare(item, filtered: true) is not { } safe) return null;
        lock (_gate)
        {
            if (!Admit(safe)) return null;
            _receipts.Add(_accepted, null);
            return _accepted;
        }
    }

    /// <summary>
    /// Wait within the time of a flush until the result of one event is known. Earlier events can still be without theirs.
    /// </summary>
    /// <param name="number">The result of <see cref="TryEnqueueForReceipt"/>.</param>
    /// <param name="start">The start that <see cref="BeginFlush"/> got.</param>
    /// <returns>Whether the sink delivered the event.</returns>
    internal bool AwaitReceipt(long number, long start) => AwaitResult(number, start) == true;

    /// <summary>As <see cref="AwaitReceipt"/>, but null if the time ended without a result. The sink can still deliver the event then.</summary>
    internal bool? AwaitResult(long number, long start)
    {
        lock (_gate)
        {
            // The caller only reports this event. Whoever closes the sink reports what else it could not send.
            long reported = _timedOutThrough;
            Wait(number, () => _receipts[number] != null, StartOfWait(start));
            _timedOutThrough = reported;
            return _receipts.Remove(number, out var delivered) ? delivered : null;
        }
    }

    /// <param name="item">A filtered event.</param>
    /// <param name="reserved">Whether it can use a place that other events cannot take.</param>
    /// <returns>False if the queue is full or closed. The run has a warning then.</returns>
    internal bool AdmitDeferred(SinkEvent item, bool reserved = false)
    {
        var counters = CurrentCounters();
        if (AdmitPrepared(new Submission(item, counters), reserved)) return true;
        if (counters?.FirstDeferredDrop() ?? Interlocked.Exchange(ref _reportedDeferredDrop, 1) == 0)
            RunHealth.Warn("SUPER-D008",
                "Selected activity telemetry could not enter a full or closed sink queue.", TraceEventType.Warning);
        return false;
    }

    // Filter it once more under the settings of its run. The result can be another instance.
    internal void FilterAndAdmitDeferred(SinkEvent item, Action<SinkEvent>? onPrepared)
    {
        if (Prepare(item) is not { } safe) return;
        onPrepared?.Invoke(safe.Item);
        AdmitDeferred(safe.Item);
    }

    private SinkDiagnostics.Counters? CurrentCounters() =>
        (RuntimeScope.Settings as RunConfiguration)?.Health.Sinks.Register(_name, this);

    // The dispatcher releases selected events under their original run's scope.
    // Selection may discard others without ever attempting a queue write.
    internal bool AdmitPrepared(SinkEvent item) => AdmitPrepared(new Submission(item, CurrentCounters()));

    private bool AdmitPrepared(Submission submission, bool reserved = false)
    {
        lock (_gate) return Admit(submission, reserved);
    }

    private Submission? Prepare(SinkEvent item, ActivityContext? context = null, bool filtered = false)
    {
        // A shared sender can serve different bindings. Never cache the first
        // producer's policy on the worker or delay redaction until export.
        var settings = context == null ? RuntimeScope.Settings : SuperExtensions.SettingsForRun(context);
        var counters = (settings as RunConfiguration)?.Health.Sinks.Register(_name, this);
        var policy = context == null ? ValueRedaction.FromSettings(settings) : ValueRedaction.ForRun(context);
        if (settings is not RunConfiguration { Failed: true } && (filtered ? item : policy.Prepare(item)) is { } safe)
            return new Submission(safe, counters);
        counters?.Drop();
        Interlocked.Increment(ref _dropped);
        return null;
    }

    private bool Admit(Submission submission, bool reserved = false)
    {
        // The worker can only make room in the meantime.
        bool full = !reserved && _options.Reserved > 0 && _channel.Reader.Count >= _options.Capacity;
        if (_closing || full || !_channel.Writer.TryWrite(submission))
        {
            submission.Counters?.Drop();
            Interlocked.Increment(ref _dropped);
            return false;
        }
        submission.Counters?.Accept();
        Interlocked.Increment(ref _accepted);
        if (!_running) StartWorker();
        else if (_accepted - _taken == 1 || _accepted - _taken == _batchSize)
            Monitor.PulseAll(_gate);
        return true;
    }

    /// <summary>
    /// For explicit calls that must wait for their own batch. Capture the target during
    /// admission so a later caller cannot extend this wait to a subsequent batch.
    /// Use <see cref="TryEnqueue"/> in ordinary tracking callbacks.
    /// </summary>
    public SinkDrainResult EnqueueAndFlush(SinkEvent item) => EnqueueAndFlush(item, null);

    /// <summary>
    /// As <see cref="EnqueueAndFlush(SinkEvent)"/>, notifying the producer of the final redacted
    /// snapshot before attempting admission. Use it to associate a receipt with the queued instance.
    /// The callback runs synchronously outside the queue lock, even if the queue later rejects the event.
    /// </summary>
    public SinkDrainResult EnqueueAndFlush(SinkEvent item, Action<SinkEvent>? onPrepared) =>
        EnqueueAndFlush(item, onPrepared, null);

    /// <summary>
    /// Submit an explicit event and wait for its batch under the sending activity's run policy.
    /// A null context selects the current synchronous callback's settings.
    /// </summary>
    public SinkDrainResult EnqueueAndFlush(SinkEvent item, Action<SinkEvent>? onPrepared, ActivityContext? context)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Prepare(item, context) is not { } safe) return SinkDrainResult.Rejected;
        onPrepared?.Invoke(safe.Item);
        long start = Environment.TickCount64;
        lock (_gate)
        {
            if (!Admit(safe)) return SinkDrainResult.Rejected;
            return Drain(start) ? SinkDrainResult.Drained : SinkDrainResult.TimedOut;
        }
    }

    /// <summary>
    /// Request immediate export of all events admitted so far. Returns false on timeout.
    /// A completed drain can include failed events. Inspect <see cref="FailedCount"/> separately.
    /// </summary>
    public bool Flush() => Flush(Environment.TickCount64);

    internal bool Flush(long start)
    {
        lock (_gate) return Drain(start);
    }

    /// <summary>
    /// Ask for the export of all events admitted so far without waiting. A caller can ask several pipelines
    /// before it waits for each of them from the same start time.
    /// </summary>
    /// <returns>The number of events admitted so far, for <see cref="AwaitCheckpoint"/>.</returns>
    internal long BeginFlush(long start)
    {
        lock (_gate)
        {
            _flushThrough = _accepted;
            _flushStarted = StartOfWait(start);
            Monitor.PulseAll(_gate);
            return _accepted;
        }
    }

    /// <summary>
    /// Whether the results of all events of one <see cref="BeginFlush"/> are known. The counters do not say this, because
    /// a later batch can have its result earlier.
    /// </summary>
    internal bool HasSettled(long through)
    {
        lock (_gate) return _processed >= through;
    }

    /// <summary>
    /// Wait until the sink has sent the events of one <see cref="BeginFlush"/>, but no longer than the given tick count.
    /// Unlike the final flush this neither reports a timeout nor uses up the time of a later one.
    /// </summary>
    /// <param name="through">The result of BeginFlush. Another run can ask a shared queue for more in the meantime.</param>
    /// <param name="until">Tick count of the end.</param>
    internal void AwaitCheckpoint(long through, long until)
    {
        lock (_gate)
        {
            // A sink that did not respond must not hold up every save of a long job.
            if (_taken < _stalledThrough || _taken >= through || _closing) return;
            Expect(until);
            try
            {
                while (_taken < through && !_closing)
                {
                    long remaining = until - Environment.TickCount64;
                    if (remaining <= 0)
                    {
                        _stalledThrough = Math.Max(_stalledThrough, through);
                        return;
                    }
                    Monitor.Wait(_gate, (int)remaining);
                }
            }
            finally { StopExpecting(until); }
        }
    }

    /// <summary>
    /// Wait for the events of one <see cref="BeginFlush"/> for half of the time that is left, because the last events of the
    /// run follow. This reports no timeout. Whoever closes the sink reports what it could not send.
    /// </summary>
    /// <param name="through">The result of BeginFlush. Another run can add events to a shared queue in the meantime.</param>
    /// <param name="start">When the flush began.</param>
    /// <param name="sent">Whether it is enough that the sink has sent the events. Their confirmations can come later.</param>
    internal void Settle(long through, long start, bool sent = false)
    {
        lock (_gate)
        {
            // This queue has answered. A late start would leave less time for the last events.
            if ((sent ? _taken : _processed) >= through) return;
            long reported = _timedOutThrough;
            Wait(through, () => (sent ? _taken : _processed) >= through, StartOfWait(start), half: true);
            _timedOutThrough = reported;
        }
    }

    /// <summary>What an unload has left for all sinks together, or null outside one.</summary>
    internal static TimeSpan? Remaining =>
        _limit is { End: < long.MaxValue } limit ? TimeSpan.FromMilliseconds(Math.Max(0, limit.End - Environment.TickCount64)) : null;

    /// <summary>
    /// The end of a run asks each sink several times. One that leaves a request unanswered gets a single timeout for
    /// all of them.
    /// </summary>
    internal static void ShareTimeouts(Action action) => RunWithin(Timeout.InfiniteTimeSpan, action);

    /// <summary>As <see cref="ShareTimeouts"/>, and limit all waits of the action on this thread together.</summary>
    internal static void RunWithin(TimeSpan limit, Action action)
    {
        var outer = _limit;
        _limit = new(outer, limit);
        try { action(); }
        finally { _limit = outer; }
    }

    // Call this under the lock. Outside RunWithin every request has its own time.
    private long StartOfWait(long start) => _limit?.StartOf(this, start) ?? start;

    private bool Drain(long start)
    {
        long target = BeginFlush(start);
        return Wait(target, () => _processed >= target, _flushStarted);
    }

    /// <summary>Stop admission. A preceding flush of the same events shares its deadline with disposal.</summary>
    public void Dispose()
    {
        long start = Environment.TickCount64;
        string? warning;
        lock (_gate)
        {
            if (_closing) return;
            BeginClose();
            start = _accepted > 0 && _accepted == _flushThrough ? _flushStarted : StartOfWait(start);
            bool alreadyTimedOut = _timedOutThrough == _accepted;
            if (!alreadyTimedOut && Wait(_accepted, IsCompleted, start)) return;
            warning = alreadyTimedOut ? null : Unfinished("disposal");
        }
        AwaitLog([GiveUp(warning)]);
    }

    internal void BeginClose()
    {
        lock (_gate)
        {
            if (_closing) return;
            Volatile.Write(ref _closing, true);
            _channel.Writer.TryComplete();
            if (!_running) StartWorker();
            else Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Ask for the end without waiting for it.</summary>
    /// <returns>The start of the time for <see cref="FinishShutdown"/>.</returns>
    internal long BeginClose(long start)
    {
        lock (_gate)
        {
            BeginClose();
            start = StartOfWait(start);
            // The wait for another sink can come first. Nothing follows this one, so it never stops.
            if (_processed < _accepted) Expect(Math.Min(start + (long)Math.Ceiling(_options.DrainTimeout.TotalMilliseconds), _limit?.End ?? long.MaxValue));
            return start;
        }
    }

    // Call these under the lock. Only the sink knows whether it waits for a better moment, and only the callers know how long
    // they wait for the sink. The end of a short wait must not take the time of a longer one.
    private void Expect(long until)
    {
        _waits.Add(until);
        TellSink();
    }

    private void StopExpecting(long until)
    {
        _waits.Remove(until);
        TellSink();
    }

    private void TellSink()
    {
        long until = _waits.DefaultIfEmpty().Max();
        // An earlier sink can use up the time that all of them share.
        if (until <= Environment.TickCount64) until = 0;
        if (until == _told || _sink is not IConfirmingSink sink) return;
        _told = until;
        try { sink.Hurry(until); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
    }

    /// <returns>Ends when the Robot log has the warning about a sink that is out of time.</returns>
    internal Task FinishShutdown(long start)
    {
        string? warning;
        lock (_gate)
        {
            bool alreadyTimedOut = _timedOutThrough >= _accepted;
            if (Wait(_accepted, IsCompleted, start)) return Task.CompletedTask;
            warning = alreadyTimedOut ? null : Unfinished("shutdown");
        }
        return GiveUp(warning);
    }

    // Call this under the lock. A sink that has every event can still be busy with its cleanup.
    private string Unfinished(string step) => _processed < _accepted ? $"Sink {step} timed out. Unsent telemetry may be lost."
        : "Sink cleanup timed out after all events were processed.";

    private Task GiveUp(string? warning)
    {
        CancelOutsideCaller();
        return warning == null ? Task.CompletedTask : Warn(warning);
    }

    // The Robot log can hang, and the end of a process may find no free thread in the pool.
    private Task Warn(string warning) => _log is not { } log ? Task.CompletedTask : Task.Factory.StartNew(
        () => log(warning, TraceEventType.Warning), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>Wait for the last warnings, because the run or the process can end now. A Robot log that hangs gets one second for all.</summary>
    internal static void AwaitLog(IEnumerable<Task> warnings) =>
        Task.WaitAny([Task.WhenAll(warnings)], (int)Math.Min(1000, Remaining?.TotalMilliseconds ?? 1000));

    private bool IsCompleted() => Completion.IsCompleted;

    // The target is a prefix of admitted records, independent of capacity and of later writers.
    // A flush marker in the bounded channel could itself be dropped when it matters most.
    private bool Wait(long target, Func<bool> done, long start, bool half = false)
    {
        long began = Environment.TickCount64, now = began;
        long end = start + (long)Math.Ceiling(_options.DrainTimeout.TotalMilliseconds);
        if (half) end = _limit?.HalfOf(this, now, end) ?? now + (end - now) / 2;
        end = Math.Min(end, _limit?.End ?? long.MaxValue);
        bool isDone = done();
        if (!isDone && now < end)
        {
            Expect(end);
            try
            {
                while (!isDone && now < end)
                {
                    Monitor.Wait(_gate, (int)(end - now));
                    now = Environment.TickCount64;
                    isDone = done();
                }
            }
            finally { StopExpecting(end); }
        }
        if (!isDone) _timedOutThrough = Math.Max(_timedOutThrough, target);
        _limit?.Add(this, now - began);
        return isDone;
    }

    // CancellationTokenSource.Cancel can execute arbitrary callbacks synchronously.
    private void CancelOutsideCaller() => ThreadPool.UnsafeQueueUserWorkItem(static state =>
    {
        try { ((CancellationTokenSource)state!).Cancel(); }
        catch (Exception) { /* A sink's cancellation callback must not escape the worker. */ }
    }, _stop);

    private void StartWorker()
    {
        // A host can wait for a flush on its only available pool thread. Do not require
        // another pool callback to launch the dedicated worker, even on a cold pipeline.
        using var flow = ExecutionContext.IsFlowSuppressed() ? (AsyncFlowControl?)null : ExecutionContext.SuppressFlow();
        _ = Task.Factory.StartNew(Work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _running = true;
    }

    /// <summary>
    /// For a sink that shortened fields of an event. Call it during <see cref="ISink.ExportAsync"/> only.
    /// </summary>
    /// <param name="position">Of the event in the batch.</param>
    /// <param name="fields">Number of shortened fields.</param>
    internal void CountTruncated(int position, int fields) => _owners?[position]?.Truncate(fields);

    private void Work()
    {
        while (true)
        {
            int count;
            lock (_gate)
            {
                // Reuse a worker for short bursts without rooting a forgotten host forever.
                if (!_closing && _taken == _accepted) Monitor.Wait(_gate, 500);
                if (_taken == _accepted)
                {
                    if (_unsettled.Count > 0)
                    {
                        Monitor.Wait(_gate);
                        continue;
                    }
                    if (_closing) break;
                    _running = false;
                    return;
                }
                long until = Environment.TickCount64 + (long)Math.Ceiling(_options.BatchDelay.TotalMilliseconds);
                while (!_closing && _flushThrough <= _taken && _accepted - _taken < _batchSize)
                {
                    long delay = until - Environment.TickCount64;
                    if (delay <= 0) break;
                    Monitor.Wait(_gate, (int)delay);
                }
                count = (int)Math.Min(_batchSize, _accepted - _taken);
                // A caller waits for the result of such an event, so it is alone in its batch. The others could fail or keep it waiting.
                foreach (long number in _receipts.Keys)
                    if (number > _taken && number <= _taken + count) count = (int)Math.Max(1, number - _taken - 1);
            }

            var batch = new SinkEvent[count];
            // A single reader and the admission count guarantee these items are available.
            for (int i = 0; i < count; i++)
            {
                _channel.Reader.TryRead(out var submission);
                batch[i] = submission.Item;
                // Batches that wait for a confirmation keep their array, so it is no larger than they are.
                if (submission.Counters != null)
                    (_owners ??= new SinkDiagnostics.Counters?[_sink is IConfirmingSink ? count : _batchSize])[i] = submission.Counters;
            }
            var delivery = Export(Array.AsReadOnly(batch));
            LinkedListNode<Unsettled> entry;
            lock (_gate)
            {
                long first = _taken + 1;
                _taken += count;
                Monitor.PulseAll(_gate);
                if (_unsettled.Count == 0 && delivery.IsCompleted)
                {
                    Report(delivery, first, count, _owners);
                    _processed += count;
                    if (_sink is IConfirmingSink) _owners = null;
                    continue;
                }
                entry = _unsettled.AddLast(new Unsettled(first, count, _owners));
            }
            _owners = null;
            delivery.ContinueWith(static (result, state) =>
            {
                var (queue, batch) = ((SinkPipeline, LinkedListNode<Unsettled>))state!;
                queue.Finish(batch, result);
            }, (this, entry), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
        try { (_sink as IDisposable)?.Dispose(); }
        catch (Exception) { AwaitLog([Warn("Could not dispose the sink.")]); }
        _shutdown.Unregister(this);
        lock (_gate)
        {
            _completion.TrySetResult();
            Monitor.PulseAll(_gate);
        }
    }

    // A flush waits for a prefix of the admitted events. A batch that overtakes an earlier one counts at once, but it
    // releases no flush. Until then only its size remains, and neighbors share one entry, because the earlier
    // confirmation can be missing for minutes.
    private void Finish(LinkedListNode<Unsettled> entry, Task<IReadOnlySet<int>> delivery)
    {
        lock (_gate)
        {
            var batch = entry.Value;
            Report(delivery, batch.First, (int)batch.Count, batch.Owners);
            batch.Owners = null;
            batch.Done = true;
            foreach (var neighbor in new[] { entry.Previous, entry.Next })
            {
                if (neighbor?.Value.Done != true) continue;
                batch.Count += neighbor.Value.Count;
                _unsettled.Remove(neighbor);
            }
            if (entry.Previous != null) return;
            _unsettled.Remove(entry);
            _processed += batch.Count;
            Monitor.PulseAll(_gate);
        }
    }

    // Count the final outcome of a batch exactly once, before releasing flush waiters. The caller holds the lock.
    private void Report(Task<IReadOnlySet<int>> delivery, long first, int count, SinkDiagnostics.Counters?[]? owners)
    {
        // Reading the exception keeps it from TaskScheduler.UnobservedTaskException. It can hold data of the sink, so nobody logs it.
        _ = delivery.Exception;
        var missing = delivery.IsCompletedSuccessfully ? delivery.Result : null;
        int failed = missing?.Count ?? count;
        Interlocked.Add(ref _failed, failed);
        Interlocked.Add(ref _exported, count - failed);
        for (int i = 0; owners != null && i < count; i++)
        {
            owners[i]?.Complete(missing?.Contains(i) == false);
            owners[i] = null;
        }
        // An event with a receipt is alone in its batch.
        if (!_receipts.ContainsKey(first)) return;
        _receipts[first] = failed == 0;
        Monitor.PulseAll(_gate);
    }

    private Task<IReadOnlySet<int>> Export(IReadOnlyList<SinkEvent> batch)
    {
        var token = _stop.Token;
        var delay = _options.RetryDelay;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (_sink is IConfirmingSink confirming) return confirming.SendAsync(batch, token).AsTask().GetAwaiter().GetResult();
                var result = _sink.ExportAsync(batch, token);
                if (result.IsCompletedSuccessfully) result.GetAwaiter().GetResult();
                else result.AsTask().GetAwaiter().GetResult();
                return Delivered;
            }
            catch (Exception ex)
            {
                if (attempt >= _options.MaxRetries || ExceptionGuard.IsFatal(ex) || token.WaitHandle.WaitOne(delay))
                    return Failed;
                Interlocked.Increment(ref _retries);
                delay = TimeSpan.FromMilliseconds(Math.Min(30000, 2 * delay.TotalMilliseconds));
            }
        }
    }
}
