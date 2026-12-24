using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;

namespace Super.Siem.Activities;

// Indexer acknowledgement. New events go out while earlier ones still wait. Neither a question nor a repeated request
// may hold them up, so each of the three has its own requests, and only the state behind _gate is shared.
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
        internal int Open { get; set; } = 1;
    }

    /// <summary>
    /// Splunk numbers the requests of a channel from zero. An indexer that restarts forgets all channels and starts again,
    /// so a number can belong to an older and to a newer request.
    /// </summary>
    private sealed class Channel
    {
        internal string Id { get; } = Guid.NewGuid().ToString("D");
        /// <summary>The number of the latest request.</summary>
        internal long Last { get; set; } = -1;
        /// <summary>A request is on its way. Its answer will show whether the indexer has restarted.</summary>
        internal bool Pending { get; set; }
        /// <summary>Numbers that Splunk confirmed in the meantime. Nobody knows yet which request each one means.</summary>
        internal HashSet<long> Early { get; } = [];
    }

    /// <summary>Requests that follow one another, because only then the numbers of their channel arrive in order.</summary>
    private sealed class Lane
    {
        internal Channel Channel { get; set; } = new();
    }

    /// <summary>Events of a batch on their way.</summary>
    /// <param name="Owner">The batch.</param>
    /// <param name="Copy">How often these events were sent, this time included.</param>
    /// <param name="Lane">The requests that go before.</param>
    private sealed record Shipment(Delivery Owner, int Copy, Lane Lane);

    /// <summary>A request that Splunk accepted and has not confirmed.</summary>
    /// <param name="shipment">Where its events come from.</param>
    /// <param name="events">What to send again if the request gets lost.</param>
    /// <param name="channel">The channel that gave the number.</param>
    /// <param name="id">The number that Splunk gave it, or null after an unreadable answer.</param>
    /// <param name="breaks">The number of broken connections before it was sent.</param>
    /// <param name="confirmed">The number of confirmed requests until then.</param>
    private sealed class Waiting(Shipment shipment, IReadOnlyList<HecEvent> events, Channel channel, long? id, int breaks, long confirmed)
    {
        internal Delivery Owner => shipment.Owner;
        internal int Copy => shipment.Copy;
        internal IReadOnlyList<HecEvent> Events => events;
        internal Channel Channel => channel;
        internal long? Id => id;
        internal int Breaks => breaks;
        internal long Confirmed => confirmed;
        internal long At { get; } = Environment.TickCount64;
        internal long Bytes { get; } = events.Sum(static item => (long)item.Json.Length);
        /// <summary>Nothing will confirm this request, so its events go out again without a further wait.</summary>
        internal bool Lost { get; set; } = id == null;
    }

    private const int MaxCopies = 3;
    internal const long MaxWaitingBytes = 16_000_000;
    private readonly object _gate = new();
    // The oldest request comes first.
    private readonly List<Waiting> _waiting = [];
    private readonly Lane _new = new(), _repeated = new();
    // Batches without a result.
    private int _batches;
    private bool _watching;
    private long _nextPoll, _confirmed;
    private TimeSpan _pause;
    // False after no acknowledgement came for all copies of a batch. Resending every later batch would only multiply the events.
    private bool _confirms = true;
    // The batch that finds out whether acknowledgements work while nothing is confirmed.
    private Delivery? _probe;

    private int Copies => _confirms ? MaxCopies : 1;

    /// <summary>Send the events. The inner task ends when Splunk has confirmed all of them or when the sink gives up.</summary>
    private async Task<Task<bool>> SendAndWatchAsync(IReadOnlyList<HecEvent> events, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(_limits.Batch);
        var delivery = new Delivery(Environment.TickCount64 + (long)_limits.Batch.TotalMilliseconds);
        lock (_gate)
        {
            _batches++;
            if (!_watching)
            {
                _watching = true;
                // The pipeline passes the same token with every batch.
                _ = WatchAsync(stop);
            }
        }
        await SendAsync(events, new(delivery, 1, _new), limit.Token).ConfigureAwait(false);
        return delivery.Result.Task;
    }

    private async Task SendAsync(IReadOnlyList<HecEvent> events, Shipment shipment, CancellationToken limit)
    {
        bool sent = false;
        try { sent = await PostEventsAsync(events, shipment, limit).ConfigureAwait(false); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
        lock (_gate)
        {
            shipment.Owner.Complete &= sent;
            Close(shipment.Owner);
        }
    }

    /// <summary>An attempt to send events starts.</summary>
    private Channel Begin(Lane lane)
    {
        lock (_gate)
        {
            lane.Channel.Pending = true;
            return lane.Channel;
        }
    }

    /// <summary>The attempt has failed. Another one can follow.</summary>
    /// <param name="channel">The channel of the attempt.</param>
    /// <param name="answered">False if the server can have taken the events anyway.</param>
    private void Fail(Channel channel, bool answered)
    {
        lock (_gate)
        {
            if (!answered) Abandon(channel);
            Settle(channel);
        }
    }

    /// <summary>Splunk gave a final answer.</summary>
    /// <param name="shipment">Where the events come from.</param>
    /// <param name="events">Those that Splunk took. They wait for their acknowledgement now.</param>
    /// <param name="channel">The channel of the request.</param>
    /// <param name="id">The number of the request, or null if the answer names none.</param>
    /// <param name="breaks">The number of broken connections before it was sent.</param>
    private void Track(Shipment shipment, IReadOnlyList<HecEvent> events, Channel channel, long? id, int breaks)
    {
        lock (_gate)
        {
            // The numbers of a channel only grow. A lower one means that the indexer forgot every earlier request.
            if (id <= channel.Last)
                foreach (var request in _waiting.Where(request => request.Channel == channel)) request.Lost = true;
            channel.Last = id ?? channel.Last;
            if (events.Count > 0)
            {
                if (id == null) Abandon(channel);
                _waiting.Add(new(shipment, events, channel, id, breaks, _confirmed));
                shipment.Owner.Open++;
                while (_waiting.Sum(static request => request.Bytes) > MaxWaitingBytes) GiveUp(_waiting[0]);
                // The next question comes soon. Requests in a quick sequence must not put it off again and again.
                _pause = _limits.FirstPoll;
                _nextPoll = Math.Min(_nextPoll, Environment.TickCount64 + (long)_pause.TotalMilliseconds);
            }
            Settle(channel);
        }
    }

    /// <summary>Ask for acknowledgements and repeat what got none, until every batch has its result.</summary>
    private async Task WatchAsync(CancellationToken stop)
    {
        var repeating = Task.CompletedTask;
        while (true)
        {
            // A new request brings the next question forward, so look more often than the current pause. After the stop,
            // a request that was on its way can still arrive.
            try { await Task.Delay(_limits.FirstPoll, stop.IsCancellationRequested ? CancellationToken.None : stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            lock (_gate)
            {
                if (stop.IsCancellationRequested) GiveUpAll();
                if (_batches == 0)
                {
                    _watching = false;
                    return;
                }
                long now = Environment.TickCount64;
                if (_waiting.Count == 0 || now < _nextPoll) continue;
                _pause = _pause * 2 < _limits.LastPoll ? _pause * 2 : _limits.LastPoll;
                _nextPoll = now + (long)_pause.TotalMilliseconds;
            }
            try { await AskAsync(stop).ConfigureAwait(false); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { lock (_gate) GiveUpAll(); }
            // Other requests can still get their acknowledgement while one is repeated for minutes.
            if (repeating.IsCompleted) repeating = RepeatAsync(stop);
        }
    }

    private async Task AskAsync(CancellationToken stop)
    {
        Waiting[] open;
        lock (_gate) open = [.. _waiting.Where(static request => !request.Lost && !request.Channel.Early.Contains(request.Id ?? -1))];
        foreach (var channel in open.GroupBy(static request => request.Channel))
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(_limits.Answer);
            var question = JsonSerializer.SerializeToUtf8Bytes(new { acks = channel.Select(static request => request.Id) });
            var reply = await PostAsync(settings.AckEndpoint, question, () => channel.Key.Id, limit.Token, poll: true).ConfigureAwait(false);
            if (reply.Status == null) return;
            var answer = Parse(reply.Body);
            lock (_gate)
            {
                if (!reply.Accepted)
                {
                    var code = Number(answer, "code");
                    if (code == AckDisabled || reply.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        // Splunk refuses to answer, so sending again cannot help.
                        GiveUpAll(Explain(reply.Status.Value, code));
                        return;
                    }
                    // Any other refusal can mean that the channel is gone after a restart.
                    foreach (var request in channel) request.Lost = true;
                    continue;
                }
                var acks = answer?["acks"] as JsonObject;
                foreach (var request in channel)
                {
                    // Splunk forgets a number as soon as it has confirmed it.
                    if (acks?[request.Id.ToString()!] is JsonValue value && value.TryGetValue(out bool done) && done) Confirm(channel.Key, request.Id!.Value);
                    // The connection broke after this request, so the indexer has probably restarted and forgotten it.
                    else if (request.Breaks != http.Breaks && request.Copy < Copies) request.Lost = true;
                }
            }
        }
    }

    private async Task RepeatAsync(CancellationToken stop)
    {
        Waiting[] all;
        lock (_gate) all = [.. _waiting];
        foreach (var request in all)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            lock (_gate)
            {
                // It can have its result since an earlier one went out.
                if (!_waiting.Contains(request)) continue;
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
                // The channel may be the reason.
                Leave(request.Channel);
                limit.CancelAfter(TimeSpan.FromMilliseconds(request.Owner.Deadline - now));
                _waiting.Remove(request);
            }
            await SendAsync(request.Events, new(request.Owner, request.Copy + 1, _repeated), limit.Token).ConfigureAwait(false);
        }
    }

    // The caller of the methods below holds the lock.

    /// <summary>Nobody knows the number of the last request of a channel.</summary>
    private void Abandon(Channel channel)
    {
        // After a restart it is the new number 0. An acknowledgement of 0 then proves nothing about the older request.
        channel.Early.Remove(0);
        foreach (var request in _waiting.Where(request => request.Channel == channel && request.Id == 0)) request.Lost = true;
        Leave(channel);
    }

    /// <summary>Nothing follows on this channel.</summary>
    private void Leave(Channel channel)
    {
        foreach (var lane in new[] { _new, _repeated })
            if (lane.Channel == channel) lane.Channel = new();
    }

    /// <summary>No request of the channel is on its way any more, so each number means its latest request.</summary>
    private void Settle(Channel channel)
    {
        channel.Pending = false;
        foreach (long number in channel.Early) Confirm(channel, number);
        channel.Early.Clear();
    }

    /// <summary>Splunk has confirmed a number.</summary>
    private void Confirm(Channel channel, long number)
    {
        if (channel.Pending)
        {
            channel.Early.Add(number);
            return;
        }
        // After a restart this can be a later request than the one in the question.
        if (_waiting.Find(request => request.Channel == channel && request.Id == number && !request.Lost) is not { } confirmed) return;
        _confirmed++;
        _confirms = true;
        _probe = null;
        _waiting.Remove(confirmed);
        Close(confirmed.Owner);
    }

    private void GiveUpAll(string? problem = null)
    {
        foreach (var request in _waiting.ToArray()) GiveUp(request, problem);
    }

    private void GiveUp(Waiting request, string? problem = null)
    {
        http.Report(problem ?? (request.Id == null ? Explain(HttpStatusCode.OK, null)
            : "accepted security events but did not confirm in time that it indexed them. They can be missing or appear twice."));
        request.Owner.Complete = false;
        _waiting.Remove(request);
        Close(request.Owner);
    }

    /// <summary>One request of the batch has its result.</summary>
    private void Close(Delivery delivery)
    {
        if (--delivery.Open > 0) return;
        if (_probe == delivery) _probe = null;
        _batches--;
        delivery.Result.TrySetResult(delivery.Complete);
    }
}
