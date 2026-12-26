using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Super.Extensions;
using Super.Shared;

namespace Super.Audit.Activities;

// Signs closed segments and delivers them in the background. A segment that cannot be delivered stays in the
// spool, where a later run on this machine finds it.
internal sealed class AuditSealer
{
    private const int MaxWaiting = 64, MaxRecovered = 20;
    private static readonly TimeSpan Attempt = TimeSpan.FromSeconds(30);
    private readonly AuditTrailSettings _settings;
    private readonly Action<string, TraceEventType>? _log;
    // The place marks a segment that this store already has. An append blob would otherwise get it again from every run.
    private readonly (IAuditStore Store, string Place)[] _stores;
    private readonly Queue<Segment> _waiting = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _stop = new(), _stopRecovery = new(), _restart = new();
    private readonly Task _work;
    // Whether this run left closed segments in the spool that it can try again, and when.
    private volatile bool _left;
    private long _recoverAt, _retryAt;
    // How many of the waiting segments the current attempt has, and its last delivery to each store.
    private int _current;
    private volatile Task<bool>[] _sent = [];
    private volatile bool _closing;
    private readonly HashSet<string> _warned = [];
    private long _stampAfter;

    internal AuditSealer(AuditTrailSettings settings, Action<string, TraceEventType>? log)
    {
        (_settings, _log) = (settings, log);
        _stores = [.. settings.Stores.Select(store => (store, AuditChain.Digest(Encoding.UTF8.GetBytes(store.Address))[..16]))];
        using var flow = ExecutionContext.IsFlowSuppressed() ? (AsyncFlowControl?)null : ExecutionContext.SuppressFlow();
        _work = Task.Run(WorkAsync);
    }

    /// <summary>Time between attempts while a key or a store does not answer.</summary>
    internal static TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Take ownership of a segment that ends with a checkpoint.</summary>
    internal void Add(Segment segment)
    {
        bool full;
        lock (_waiting)
        {
            // Keep the number of open files small during a long outage. The next recovery finds this one again.
            full = _waiting.Count >= MaxWaiting;
            if (full) segment.Dispose();
            else _waiting.Enqueue(segment);
        }
        // The queue can still empty itself before the run ends, and then nothing else would say that this one is left.
        if (full)
        {
            _left = true;
            Warn();
        }
        _signal.Release();
    }

    /// <summary>Wait for the segments of this run. Whatever is left then stays in the spool.</summary>
    internal void Finish(TimeSpan limit)
    {
        _closing = true;
        _stopRecovery.Cancel();
        _signal.Release();
        // Leave the caller time to log before its own limit ends.
        limit -= TimeSpan.FromMilliseconds(200);
        if (_work.Wait(limit / 2)) return;
        // A store that does not answer must not keep the last segments from one that has nothing else to do. The last attempt has all of them.
        bool more;
        lock (_waiting) more = _waiting.Count > _current;
        int busy = _sent.Count(static delivery => !delivery.IsCompleted);
        if (more && busy > 0 && busy < _stores.Length) _restart.Cancel();
        if (_work.Wait(limit / 2)) return;
        Warn();
        _stop.Cancel();
    }

    private async Task WorkAsync()
    {
        try
        {
            await RecoverAsync().ConfigureAwait(false);
            for (bool failed = false; ;)
            {
                var wait = failed || _left ? TimeSpan.FromMilliseconds(Math.Max(0, (failed ? _retryAt : _recoverAt) - Environment.TickCount64)) : Timeout.InfiniteTimeSpan;
                await _signal.WaitAsync(wait, _stop.Token).ConfigureAwait(false);
                // Finish sends a signal after it sets this, so its last attempt always follows.
                bool before = failed, closing = _closing;
                failed = !await DrainAsync().ConfigureAwait(false);
                if (closing) break;
                // The run's own segments can all succeed while an earlier one still waits.
                if (!failed && (before || _left && Environment.TickCount64 >= _recoverAt)) await RecoverAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            lock (_waiting)
            {
                if (_waiting.Count > 0) Warn();
                foreach (var item in _waiting) item.Dispose();
                _waiting.Clear();
            }
        }
    }

    private async Task<bool> DrainAsync()
    {
        // Every new checkpoint gets here. It does not bring a service back that has just failed.
        bool closing = _closing;
        if (!closing && Environment.TickCount64 < _retryAt) return false;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, closing ? default : _restart.Token);
        while (true)
        {
            Segment[] waiting;
            lock (_waiting)
            {
                waiting = [.. _waiting];
                _current = waiting.Length;
            }
            if (waiting.Length == 0) return true;
            var failed = new HashSet<string>();
            try
            {
                try { await DeliverAsync(waiting, failed, stop.Token).ConfigureAwait(false); }
                finally
                {
                    // Each store takes them in order, so the complete ones are always in front.
                    foreach (var segment in waiting.TakeWhile(IsDelivered))
                    {
                        segment.Delete();
                        lock (_waiting) _waiting.Dequeue();
                    }
                }
                if (failed.Count == 0) continue;
            }
            // Errors of a service or a key can contain addresses and account details.
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
            Warn();
            _retryAt = Environment.TickCount64 + (long)RetryDelay.TotalMilliseconds;
            return false;
        }
    }

    // Finish what an earlier process left behind. The run's own segments go first, and its end never waits for this.
    private async Task RecoverAsync()
    {
        _left = false;
        try
        {
            int sent = 0;
            var failed = new HashSet<string>();
            foreach (var segment in _settings.Spool.Abandoned())
            {
                using (segment)
                {
                    // After an outage of one store, most of the files can wait only for that one.
                    if (_stores.Any(store => !failed.Contains(store.Place) && !segment.HasMark(store.Place))) sent++;
                    try { await DeliverAsync([segment], failed, _stopRecovery.Token).ConfigureAwait(false); }
                    // Leave a damaged file for a person. It must not stop the ones after it.
                    catch (FormatException)
                    {
                        Warn("The audit trail cannot read an earlier local file and leaves it in its folder.");
                        continue;
                    }
                    if (IsDelivered(segment)) segment.Delete();
                }
                if (failed.Count > 0 && !_closing) Warn();
                bool own = await DrainAsync().ConfigureAwait(false);
                if (sent == MaxRecovered || failed.Count == _stores.Length || _closing || !own && failed.Count == 0)
                {
                    _left = true;
                    return;
                }
            }
            if (failed.Count > 0) _left = true;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            _left = true;
            if (!_closing) Warn();
        }
        finally { _recoverAt = Environment.TickCount64 + (long)RetryDelay.TotalMilliseconds; }
    }

    private bool IsDelivered(Segment segment) => _stores.All(store => segment.HasMark(store.Place));

    // Each store gets the segments in order and at its own pace. One that fails or does not answer never holds up another.
    // It is added to the failed ones, and nobody asks it again with the same set.
    private async Task DeliverAsync(Segment[] segments, HashSet<string> failed, CancellationToken stop)
    {
        var stores = _stores.Where(store => !failed.Contains(store.Place)).ToArray();
        var sent = _sent = Array.ConvertAll(stores, _ => Task.FromResult(true));
        try
        {
            foreach (var segment in segments)
            {
                if (stores.All(store => segment.HasMark(store.Place))) continue;
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                limit.CancelAfter(Attempt);
                var id = await SignAsync(segment, limit.Token).ConfigureAwait(false);
                for (int i = 0; i < stores.Length; i++) sent[i] = SendAsync(sent[i], stores[i], segment, id, stop);
            }
        }
        finally
        {
            bool[] complete = await Task.WhenAll(sent).ConfigureAwait(false);
            for (int i = 0; i < stores.Length; i++) if (!complete[i]) failed.Add(stores[i].Place);
        }
    }

    private async Task<bool> SendAsync(Task<bool> before, (IAuditStore Store, string Place) to, Segment segment, (Guid Chain, int Checkpoint) id, CancellationToken stop)
    {
        if (!await before.ConfigureAwait(false)) return false;
        try
        {
            SealedSegment content;
            lock (segment)
            {
                if (segment.HasMark(to.Place)) return true;
                content = new(id.Chain, id.Checkpoint, segment.Read());
            }
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(Attempt);
            await to.Store.SaveAsync(content, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return false; }
        lock (segment)
            try
            {
                segment.Mark(to.Place);
                // At once, so that only what is missing somewhere is left if the run ends here.
                if (IsDelivered(segment)) segment.Delete();
            }
            // On a full disk only this process remembers it. Who takes a complete file over deletes it.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return true;
    }

    private async Task<(Guid Chain, int Checkpoint)> SignAsync(Segment segment, CancellationToken cancellation)
    {
        byte[][] lines = Lines(segment.Read());
        var (first, last) = (Parse(lines[0]), Parse(lines[^1]));
        Guid chain;
        int checkpoint;
        byte[] record = lines[^1];
        try
        {
            chain = first[AuditChain.Id]!.GetValue<Guid>();
            checkpoint = int.Parse(first[AuditChain.Checkpoint]!.GetValue<string>()["checkpoint-".Length..], System.Globalization.CultureInfo.InvariantCulture);
            if (CheckpointSignature.Read(last) != null) return (chain, checkpoint);
            if (last[AuditChain.Name]!.GetValue<string>() != AuditChain.Sealed)
            {
                // The process ended without a checkpoint. Say so, because nobody watched the file since then.
                var closing = AuditChain.Event(first, AuditChain.Sealed, "Reported", DateTime.UtcNow);
                closing[AuditChain.End] = AuditChain.Abandoned;
                record = AuditChain.Link(closing, chain, last[AuditChain.Sequence]!.GetValue<long>() + 1, AuditChain.Digest(record), checkpoint);
                segment.Append([.. record, (byte)'\n']);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NullReferenceException or ArgumentOutOfRangeException or OverflowException)
        {
            throw new FormatException("The segment has no chain.");
        }

        var signature = new CheckpointSignature
        {
            Algorithm = _settings.Signer.Algorithm.ToString(), KeyId = _settings.Signer.KeyId,
            Time = DateTime.UtcNow.ToString("O"), CheckpointSha256 = AuditChain.Digest(record)
        };
        signature.Value = await _settings.Signer.SignAsync(signature.SigningDigest(), cancellation).ConfigureAwait(false);
        if (_settings.Timestamps is { } timestamps) signature.Token = await StampAsync(timestamps, signature, cancellation).ConfigureAwait(false);
        segment.Append([.. signature.ToLine(), (byte)'\n']);
        return (chain, checkpoint);
    }

    // The signature is worth more off this machine than here without a timestamp. Verify reports the missing one.
    private async Task<byte[]?> StampAsync(TimestampClient timestamps, CheckpointSignature signature, CancellationToken cancellation)
    {
        // An authority that does not answer costs its whole limit. Do not pay that again for each waiting segment.
        if (Environment.TickCount64 < _stampAfter) return null;
        // Leave time for the delivery, also when the run ends now.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Min(_settings.Flush.TotalSeconds / 2, 5)));
        try { return await timestamps.StampAsync(signature.TimestampDigest(), limit.Token).ConfigureAwait(false); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            if (limit.IsCancellationRequested) _stampAfter = Environment.TickCount64 + (long)RetryDelay.TotalMilliseconds;
            Warn("The audit trail got no timestamp for a checkpoint and sent it without one.");
            return null;
        }
    }

    private static byte[][] Lines(byte[] content)
    {
        var lines = new List<byte[]>();
        for (int at = 0, end; at < content.Length && (end = Array.IndexOf(content, (byte)'\n', at)) >= 0; at = end + 1) lines.Add(content[at..end]);
        return lines.Count > 0 ? [.. lines] : throw new FormatException("The segment is empty.");
    }

    private static JsonObject Parse(byte[] line)
    {
        try { return JsonNode.Parse(line) as JsonObject ?? throw new FormatException("Expected a JSON object."); }
        catch (System.Text.Json.JsonException) { throw new FormatException("Expected a JSON object."); }
    }

    private void Warn(string message = "The audit trail could not sign or send every checkpoint yet. They stay in the local folder for another attempt.")
    {
        // Once for each problem. A missing timestamp must not hide that checkpoints are left on the disk.
        lock (_warned) if (!_warned.Add(message)) return;
        _log?.Invoke(message, TraceEventType.Warning);
    }
}
