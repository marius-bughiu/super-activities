using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;

namespace Super.Siem.Activities;

// Indexer acknowledgement. New batches go out while earlier ones still wait, so a missing acknowledgement never keeps
// an event from being sent. The channel numbers its requests, and the indexer forgets them all when it restarts.
internal sealed partial class SplunkSink
{
    /// <summary>One batch and the requests that carry it.</summary>
    /// <param name="deadline">When the batch counts as failed, in milliseconds of the tick count.</param>
    private sealed class Delivery(long deadline)
    {
        internal long Deadline => deadline;
        internal TaskCompletionSource<bool> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Complete { get; set; } = true;
        /// <summary>Requests without a result.</summary>
        internal int Open { get; set; }
    }

    /// <summary>A request that Splunk accepted and has not confirmed.</summary>
    /// <param name="Owner">The batch of its events.</param>
    /// <param name="Events">What to send again if the request gets lost.</param>
    /// <param name="Copy">How often these events were sent, this request included.</param>
    /// <param name="Channel">The channel that gave the number.</param>
    /// <param name="Id">The number that Splunk gave it, or null after an unreadable answer.</param>
    /// <param name="Breaks">The number of broken connections until then.</param>
    /// <param name="Confirmed">The number of confirmed requests until then.</param>
    private sealed record Waiting(Delivery Owner, IReadOnlyList<HecEvent> Events, int Copy, string Channel, long? Id, int Breaks, long Confirmed)
    {
        internal long At { get; } = Environment.TickCount64;
        internal long Bytes { get; } = Events.Sum(static item => (long)item.Json.Length);
        /// <summary>Nothing will confirm this request, so its events go out again without a further wait.</summary>
        internal bool Lost { get; set; } = Id == null;
    }

    private const int MaxCopies = 3;
    internal const long MaxWaitingBytes = 16_000_000;
    // Held during a request. The worker of the pipeline and the watcher take turns.
    private readonly SemaphoreSlim _turn = new(1);
    private readonly List<Waiting> _waiting = [];
    private string _channel = NewChannel();
    private bool _watching;
    private long _nextPoll, _confirmed;
    private TimeSpan _pause;
    // False after no acknowledgement came for all copies of a batch. Resending every later batch would only multiply the events.
    private bool _confirms = true;
    // The batch that finds out whether acknowledgements work while nothing is confirmed.
    private Delivery? _probe;

    private int Copies => _confirms ? MaxCopies : 1;

    private static string NewChannel() => Guid.NewGuid().ToString("D");

    /// <summary>Send the events. The inner task ends when Splunk has confirmed all of them or when the sink gives up.</summary>
    private async Task<Task<bool>> SendAndWatchAsync(IReadOnlyList<HecEvent> events, CancellationToken stop)
    {
        await _turn.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(_limits.Batch);
            var delivery = new Delivery(Environment.TickCount64 + (long)_limits.Batch.TotalMilliseconds) { Open = 1 };
            delivery.Complete &= await PostEventsAsync(events, delivery, 1, limit.Token).ConfigureAwait(false);
            Close(delivery);
            while (_waiting.Sum(static request => request.Bytes) > MaxWaitingBytes && _waiting.Find(request => request.Owner != delivery) is { } oldest)
                GiveUp(oldest);
            return delivery.Result.Task;
        }
        finally
        {
            if (!_watching && _waiting.Count > 0)
            {
                _watching = true;
                // The pipeline passes the same token with every batch.
                _ = WatchAsync(stop);
            }
            _turn.Release();
        }
    }

    /// <summary>Remember what was accepted. False if Splunk does not confirm events for this token.</summary>
    private bool Track(Delivery delivery, IReadOnlyList<HecEvent> events, int copy, JsonObject? answer)
    {
        var id = Number(answer, "ackId");
        if (id == null && answer != null)
        {
            http.Report(Explain(HttpStatusCode.OK, AckDisabled));
            return false;
        }
        // The same number twice means that the indexer restarted in between and forgot every earlier request.
        if (id != null && _waiting.Exists(request => request.Channel == _channel && request.Id == id))
            foreach (var request in _waiting.Where(request => request.Channel == _channel)) request.Lost = true;
        _waiting.Add(new(delivery, events, copy, _channel, id, http.Breaks, _confirmed));
        delivery.Open++;
        _pause = _limits.FirstPoll;
        _nextPoll = Environment.TickCount64 + (long)_pause.TotalMilliseconds;
        return true;
    }

    /// <summary>Ask for acknowledgements and repeat what got none, until nothing waits.</summary>
    private async Task WatchAsync(CancellationToken stop)
    {
        for (bool more = true; more;)
        {
            // A new batch brings the next question forward, so look more often than the current pause.
            try { await Task.Delay(_limits.FirstPoll, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            await _turn.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (stop.IsCancellationRequested) _waiting.ToList().ForEach(request => GiveUp(request));
                else if (Environment.TickCount64 >= _nextPoll)
                {
                    _pause = _pause * 2 < _limits.LastPoll ? _pause * 2 : _limits.LastPoll;
                    _nextPoll = Environment.TickCount64 + (long)_pause.TotalMilliseconds;
                    await AskAsync(stop).ConfigureAwait(false);
                    await RepeatAsync(stop).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { _waiting.ToList().ForEach(request => GiveUp(request)); }
            finally
            {
                more = _watching = _waiting.Count > 0;
                _turn.Release();
            }
        }
    }

    private async Task AskAsync(CancellationToken stop)
    {
        foreach (var channel in _waiting.Where(request => !request.Lost).GroupBy(request => request.Channel).ToArray())
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(_limits.Answer);
            var question = JsonSerializer.SerializeToUtf8Bytes(new { acks = channel.Select(request => request.Id) });
            var reply = await PostAsync(settings.AckEndpoint, question, () => channel.Key, limit.Token, poll: true).ConfigureAwait(false);
            if (reply.Status == null) return;
            var answer = Parse(reply.Body);
            if (!reply.Accepted)
            {
                var code = Number(answer, "code");
                if (code == AckDisabled || reply.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    // Splunk refuses to answer, so sending again cannot help.
                    _waiting.ToList().ForEach(request => GiveUp(request, Explain(reply.Status.Value, code)));
                    return;
                }
                // Any other refusal can mean that the channel is gone after a restart.
                foreach (var request in channel) request.Lost = true;
                continue;
            }
            foreach (var request in channel)
            {
                // Splunk forgets a number as soon as it has confirmed it.
                if (answer?["acks"] is JsonObject acks && acks[request.Id.ToString()!] is JsonValue value && value.TryGetValue(out bool done) && done)
                {
                    _confirmed++;
                    _confirms = true;
                    _probe = null;
                    _waiting.Remove(request);
                    Close(request.Owner);
                }
                // The connection broke after this request, so the indexer has probably restarted and forgotten it.
                else if (request.Breaks != http.Breaks && request.Copy < Copies) request.Lost = true;
            }
        }
    }

    private async Task RepeatAsync(CancellationToken stop)
    {
        string old = _channel;
        foreach (var request in _waiting.ToArray())
        {
            long now = Environment.TickCount64;
            bool ended = now >= request.Owner.Deadline, silent = request.Confirmed == _confirmed;
            if (!ended && !request.Lost && now - request.At < _limits.Acknowledge.TotalMilliseconds) continue;
            if (ended || request.Copy >= Copies)
            {
                if (silent && !ended) _confirms = false;
                GiveUp(request);
                continue;
            }
            // Acknowledgements may not work here at all. One batch finds out, and the others wait for its result.
            if (silent && !request.Lost && (_probe ??= request.Owner) != request.Owner) continue;
            if (_channel == old) _channel = NewChannel();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromMilliseconds(request.Owner.Deadline - now));
            _waiting.Remove(request);
            bool sent = false;
            try { sent = await PostEventsAsync(request.Events, request.Owner, request.Copy + 1, limit.Token).ConfigureAwait(false); }
            finally
            {
                request.Owner.Complete &= sent;
                Close(request.Owner);
            }
        }
    }

    private void GiveUp(Waiting request, string problem =
        "accepted security events but did not confirm in time that it indexed them. They can be missing or appear twice.")
    {
        http.Report(problem);
        request.Owner.Complete = false;
        _waiting.Remove(request);
        Close(request.Owner);
    }

    /// <summary>One request of the batch has its result.</summary>
    private void Close(Delivery delivery)
    {
        if (--delivery.Open > 0) return;
        if (_probe == delivery) _probe = null;
        delivery.Result.TrySetResult(delivery.Complete);
    }
}
