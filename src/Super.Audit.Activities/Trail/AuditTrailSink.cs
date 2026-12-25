using System.Diagnostics;
using System.Text.Json.Nodes;
using Super.Extensions;
using Super.Shared;

namespace Super.Audit.Activities;

// Links the records of one run and writes them to the spool. It runs on the worker of its queue, so the
// workflow never waits for the disk, a key or the network.
internal sealed class AuditTrailSink : ISink, IDisposable
{
    // With the 64 KiB limit of a record, a segment stays below the 4 MiB that every storage API version accepts.
    internal const int BatchSize = 32;
    internal const int SegmentBytes = 1024 * 1024;

    private readonly object _gate = new();
    private readonly AuditTrailSettings _settings;
    private readonly AuditSealer _sealer;
    private readonly JsonObject _opening;
    private readonly Action<string, TraceEventType>? _log;
    private readonly Timer _age;
    private readonly Guid _chain = Guid.NewGuid();
    private Segment? _segment;
    private string? _previous;
    private long _sequence, _reportedLoss;
    private int _checkpoint = 1, _records;
    private readonly HashSet<string> _warned = [];
    private bool _lossReported;
    private volatile string _end = AuditChain.Released;

    internal AuditTrailSink(AuditTrailSettings settings, string opening, Action<string, TraceEventType>? log)
    {
        (_settings, _opening, _log) = (settings, JsonNode.Parse(opening)!.AsObject(), log);
        // Without this link nobody would miss a chain that was removed as a whole.
        if (_opening[AuditChain.JobKey]?.GetValue<string>() is { } job && Replace(job, _chain) is { } before) _opening[AuditChain.Before] = before;
        _sealer = new(settings, log);
        _age = new(_ => Expire());
    }

    // The latest chain of each job in this process. A Robot starts a process for each job. Another host can run
    // many jobs, and forgetting some of them only loses the link.
    private static readonly Dictionary<string, Guid> Latest = new(StringComparer.Ordinal);

    private static Guid? Replace(string job, Guid chain)
    {
        lock (Latest)
        {
            Guid? before = Latest.TryGetValue(job, out var found) ? found : null;
            if (before == null && Latest.Count == 1000) Latest.Clear();
            Latest[job] = chain;
            return before;
        }
    }

    /// <summary>How many records never reached this sink or could not be written.</summary>
    internal Func<long> Lost { get; set; } = static () => 0;

    /// <summary>How the run ends. Set it before the queue closes.</summary>
    internal string End { set => _end = value; }

    public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { Write(batch.Select(static item => JsonNode.Parse(item.Properties["Record"])!.AsObject())); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                Warn("The audit trail lost records because it could not write to its local folder. The chain will show a gap.");
                _lossReported = true;
                throw;
            }
            if (_records >= _settings.CheckpointRecords || _segment!.Length >= SegmentBytes) TryClose(AuditChain.Continued);
        }
        return ValueTask.CompletedTask;
    }

    // Either all of these records become part of the chain or none does.
    private void Write(IEnumerable<JsonObject> records, string? end = null)
    {
        var (sequence, previous, count, lost) = (_sequence, _previous, 0, Lost());
        var lines = new MemoryStream();
        void Add(JsonObject record)
        {
            byte[] line = AuditChain.Link(record, _chain, sequence++, previous, _checkpoint);
            previous = AuditChain.Digest(line);
            lines.Write(line);
            lines.WriteByte((byte)'\n');
            count++;
        }

        if (sequence == 0) Add(_opening.DeepClone().AsObject());
        if (lost > _reportedLoss)
        {
            var gap = AuditChain.Event(_opening, AuditChain.Gap, "Reported", DateTime.UtcNow);
            gap[AuditChain.LostRecords] = lost - _reportedLoss;
            Add(gap);
        }
        foreach (var record in records) Add(record);
        if (end != null)
        {
            var checkpoint = AuditChain.Event(_opening, AuditChain.Sealed, "Reported", DateTime.UtcNow);
            checkpoint[AuditChain.End] = end;
            Add(checkpoint);
        }

        if (_segment == null)
        {
            _segment = _settings.Spool.Create();
            _age.Change(_settings.CheckpointAge, Timeout.InfiniteTimeSpan);
        }
        _segment.Append(lines.GetBuffer().AsSpan(0, (int)lines.Length));
        bool gapAdded = lost > _reportedLoss;
        (_sequence, _previous, _reportedLoss) = (sequence, previous, lost);
        _records += count;
        // A write error was already reported when it happened. Every other loss only shows up in this number.
        if (!gapAdded || _lossReported) return;
        _lossReported = true;
        Warn("The audit trail lost records because its queue was full or a record was too large or invalid. The chain shows a gap.");
    }

    private bool TryClose(string end)
    {
        try
        {
            Write([], end);
            _sealer.Add(_segment!);
            (_segment, _records) = (null, 0);
            _checkpoint++;
            return true;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Keep the segment. Another one would fork the chain when a later process closes this one.
            Warn("The audit trail could not write a checkpoint.");
            return false;
        }
    }

    // Do not wait for the next record. The last ones before a crash or a long wait need a signature too.
    private void Expire()
    {
        lock (_gate)
            if (_segment != null && !TryClose(AuditChain.Continued)) _age.Change(_settings.CheckpointAge, Timeout.InfiniteTimeSpan);
    }

    private void Warn(string message)
    {
        if (_warned.Add(message)) _log?.Invoke(message, TraceEventType.Warning);
    }

    /// <summary>Write the last checkpoint and wait for its delivery, within the flush limit of the trail.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _age.Dispose();
            if (!TryClose(_end)) _segment?.Dispose();
            _segment = null;
        }
        _sealer.Finish(_settings.Flush);
    }
}
