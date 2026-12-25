using System.Net;
using System.Text.Json;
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
        internal TaskCompletionSource<IReadOnlySet<int>> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>The positions of the events that Splunk refused or did not confirm.</summary>
        internal HashSet<int> Missing { get; } = [];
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
        /// <summary>Requests whose number Splunk confirmed in the meantime. Nobody knows yet whether it meant them.</summary>
        internal HashSet<Waiting> Early { get; } = [];
        /// <summary>A question about this channel is on its way.</summary>
        internal bool Asked { get; set; }
        /// <summary>When the next question is due, in milliseconds of the tick count, and the wait after it.</summary>
        internal long NextPoll { get; set; } = long.MaxValue;
        internal TimeSpan Pause { get; set; }
    }

    /// <summary>Requests that follow one another, because only then the numbers of their channel arrive in order.</summary>
    private sealed class Lane
    {
        internal Channel Channel { get; set; } = new();
        /// <summary>The number of signs of a restart before its latest request.</summary>
        internal int Breaks { get; set; }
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
    /// <param name="breaks">The number of signs of a restart before it was sent.</param>
    /// <param name="confirmed">The number of confirmed requests until then.</param>
    private sealed class Waiting(Shipment shipment, IReadOnlyList<HecEvent> events, Channel channel, long? id, int breaks, long confirmed)
    {
        private IReadOnlyList<HecEvent>? _events = events;
        internal Delivery Owner => shipment.Owner;
        internal int Copy => shipment.Copy;
        internal Channel Channel => channel;
        internal long? Id => id;
        internal int Breaks => breaks;
        internal long Confirmed => confirmed;
        internal long At { get; } = Environment.TickCount64;
        internal long Bytes { get; } = events.Sum(static item => (long)item.Json.Length);
        /// <summary>Nothing will confirm this request, so its events go out again without a further wait.</summary>
        internal bool Lost { get; set; } = id == null;
        /// <summary>
        /// The indexer has restarted, or the connection broke and it can have. That is a reason for a copy also where
        /// acknowledgements never came.
        /// </summary>
        internal bool Forgotten { get; set; }

        /// <summary>The request has a result or went out again.</summary>
        internal bool Done => _events == null;

        /// <summary>Hand over the events. A question on its way can name this request for longer and must not keep them.</summary>
        internal IReadOnlyList<HecEvent> Release()
        {
            var released = _events!;
            _events = null;
            return released;
        }
    }

    private const int MaxCopies = 3, MaxQuestions = 8;
    internal const long MaxWaitingBytes = 16_000_000;
    private readonly object _gate = new();
    // The oldest request comes first. There can be thousands, and each lock holds up the next batch.
    private readonly LinkedList<Waiting> _waiting = new();
    private readonly Dictionary<Waiting, LinkedListNode<Waiting>> _places = [];
    private long _waitingBytes;
    private readonly Lane _new = new(), _repeated = new();
    // Batches without a result, and questions on their way.
    private int _batches, _questions;
    private bool _watching;
    // How often an answer showed that the indexer had restarted, and the number of all signs that the watcher knows.
    private int _restarts, _seen;
    // Set without the lock when somebody begins to wait for the events.
    private volatile bool _askSoon;
    private long _confirmed;
    // False after no acknowledgement came for all copies of a batch. Resending every later batch would only multiply the events.
    private bool _confirms = true;
    // The batch that finds out whether acknowledgements work while nothing is confirmed.
    private Delivery? _probe;

    private int Copies => _confirms ? MaxCopies : 1;
    /// <summary>
    /// The signs of a restart so far. Nobody knows which indexer it was or whether it had an earlier request. The next
    /// answer to a question shows whether that one still needs a copy.
    /// </summary>
    private int Breaks => http.Breaks + _restarts;

    /// <summary>Send the events. The inner task ends when Splunk has confirmed all of them or when the sink gives up.</summary>
    private async Task<Task<IReadOnlySet<int>>> SendAndWatchAsync(IReadOnlyList<HecEvent> events, CancellationToken stop)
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
        var missing = Positions(events);
        try { await PostEventsAsync(events, missing, shipment, limit).ConfigureAwait(false); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
        lock (_gate)
        {
            shipment.Owner.Missing.UnionWith(missing);
            Close(shipment.Owner);
        }
    }

    /// <summary>An attempt to send events starts.</summary>
    private (Channel Channel, int Breaks) Begin(Lane lane)
    {
        lock (_gate)
        {
            // After a restart the old channel would give numbers that its earlier requests have too.
            if (lane.Breaks != Breaks) (lane.Channel, lane.Breaks) = (new(), Breaks);
            lane.Channel.Pending = true;
            return (lane.Channel, lane.Breaks);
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
    /// <param name="breaks">The number of signs of a restart before it was sent.</param>
    /// <param name="counted">Whether Splunk can have given the request a number, even if the answer does not name it.</param>
    private void Track(Shipment shipment, IReadOnlyList<HecEvent> events, Channel channel, long? id, int breaks, bool counted)
    {
        lock (_gate)
        {
            // The numbers of a channel only grow. A lower one means that the indexer forgot every earlier request.
            if (id <= channel.Last)
            {
                foreach (var request in _waiting.Where(request => request.Channel == channel)) request.Lost = request.Forgotten = true;
                // It can have had the requests of other channels too. If there was a sign while this request was on its
                // way, it was the same restart.
                if (breaks == Breaks) _restarts++;
                breaks = Breaks;
            }
            channel.Last = id ?? channel.Last;
            // Before anything about the channel is settled, because an early confirmation can mean this request.
            if (counted && id == null) Abandon(channel);
            if (events.Count > 0)
            {
                var request = new Waiting(shipment, events, channel, id, breaks, _confirmed);
                _places.Add(request, _waiting.AddLast(request));
                _waitingBytes += request.Bytes;
                shipment.Owner.Open++;
                while (_waitingBytes > MaxWaitingBytes) GiveUp(_waiting.First!.Value);
            }
            AskSoon();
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
            List<(Channel, long[])> due;
            lock (_gate)
            {
                if (stop.IsCancellationRequested) GiveUpAll();
                // A copy of another batch can be on its way for minutes, so this does not wait for it.
                long now = Environment.TickCount64;
                foreach (var request in _waiting.Where(request => now >= request.Owner.Deadline).ToArray()) GiveUp(request);
                // Until its last copy has returned, a watcher for the next batch could send another one at the same time.
                if (_batches == 0 && repeating.IsCompleted)
                {
                    _watching = false;
                    return;
                }
                bool soon = _seen != Breaks;
                if (_askSoon)
                {
                    _askSoon = false;
                    // The caller can be gone already.
                    soon |= http.Hurried;
                }
                if (soon)
                {
                    _seen = Breaks;
                    AskSoon();
                }
                due = TakeQuestions();
            }
            // Each channel gets its answer on its own, because one that never comes must not keep the others waiting.
            foreach (var (channel, numbers) in due) _ = AskAsync(channel, numbers, stop);
            // Other requests can still get their acknowledgement while one is repeated for minutes.
            if (repeating.IsCompleted) repeating = RepeatAsync(stop);
        }
    }

    /// <summary>Ask whether requests of a channel are written.</summary>
    private async Task AskAsync(Channel channel, long[] numbers, CancellationToken stop)
    {
        Waiting[] asked = [];
        var named = numbers.ToHashSet();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(_limits.Answer);
            var question = JsonSerializer.SerializeToUtf8Bytes(new { acks = numbers });
            var reply = await PostAsync(settings.AckEndpoint, question, () =>
            {
                // An answer is never older than its question, so it means the requests that have the numbers now or later.
                // Between two attempts the indexer can restart and give a number to another request.
                lock (_gate) asked = [.. Open(channel).Where(request => named.Contains(request.Id!.Value))];
                return channel.Id;
            }, limit.Token, poll: true).ConfigureAwait(false);
            lock (_gate) Read(reply, asked);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { lock (_gate) GiveUpAll(); }
        finally
        {
            lock (_gate)
            {
                _questions--;
                channel.Asked = false;
                channel.NextPoll = Environment.TickCount64 + (long)channel.Pause.TotalMilliseconds;
            }
        }
    }

    private async Task RepeatAsync(CancellationToken stop)
    {
        while (true)
        {
            Waiting? request;
            IReadOnlyList<HecEvent> events;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            lock (_gate)
            {
                long now = Environment.TickCount64;
                // Take only one at a time. The others can get their result while it is on its way, and then their events
                // must not stay in memory.
                request = _waiting.FirstOrDefault(item => IsDue(item, now));
                if (request == null) return;
                bool silent = request.Confirmed == _confirmed;
                if (request.Copy >= (request.Forgotten ? MaxCopies : Copies))
                {
                    if (silent) _confirms = false;
                    GiveUp(request);
                    continue;
                }
                if (silent && !request.Lost) _probe = request.Owner;
                // The channel may be the reason.
                Leave(request.Channel);
                limit.CancelAfter(TimeSpan.FromMilliseconds(request.Owner.Deadline - now));
                events = Remove(request);
            }
            await SendAsync(events, new(request.Owner, request.Copy + 1, _repeated), limit.Token).ConfigureAwait(false);
        }
    }

    // The caller of the methods below holds the lock.

    /// <summary>The requests of a channel whose acknowledgement can still come.</summary>
    private IEnumerable<Waiting> Open(Channel channel) =>
        _waiting.Where(request => request.Channel == channel && !request.Lost && !channel.Early.Contains(request));

    /// <summary>
    /// Bring the next question about every channel forward. The run can end now or after a new request, and after a restart there
    /// must be time to send the events of older channels again. Requests in a quick sequence must not put it off again and again.
    /// </summary>
    private void AskSoon()
    {
        long soon = Environment.TickCount64 + (long)_limits.FirstPoll.TotalMilliseconds;
        foreach (var request in _waiting)
            (request.Channel.Pause, request.Channel.NextPoll) = (_limits.FirstPoll, Math.Min(request.Channel.NextPoll, soon));
    }

    /// <summary>The channels to ask about now, with the numbers of their requests.</summary>
    private List<(Channel, long[])> TakeQuestions()
    {
        long now = Environment.TickCount64;
        var due = new List<(Channel, long[])>();
        foreach (var channel in _waiting.Select(static request => request.Channel).Distinct()
                     .Where(channel => !channel.Asked && channel.NextPoll <= now).OrderBy(static channel => channel.NextPoll))
        {
            if (_questions >= MaxQuestions) break;
            long[] numbers = [.. Open(channel).Select(static request => request.Id!.Value)];
            if (numbers.Length == 0) continue;
            _questions++;
            channel.Asked = true;
            // The end of the run would pass during a long pause, although Splunk has written the events.
            var longest = http.Hurried ? TimeSpan.FromMilliseconds(Math.Min(SecurityHttp.HurriedWaitMs, _limits.LastPoll.TotalMilliseconds)) : _limits.LastPoll;
            channel.Pause = channel.Pause * 2 < longest ? channel.Pause * 2 : longest;
            due.Add((channel, numbers));
        }
        return due;
    }

    /// <summary>Whether a request goes out again now or has used up its copies.</summary>
    private bool IsDue(Waiting request, long now)
    {
        if (now >= request.Owner.Deadline) return false;
        if (request.Lost) return true;
        // The answer to a question on its way can still confirm it.
        if (request.Channel.Asked || now - request.At < _limits.Acknowledge.TotalMilliseconds) return false;
        // Acknowledgements may not work here at all. One batch finds out, and the others wait for its result.
        return request.Confirmed != _confirmed || request.Copy >= Copies || _probe == null || _probe == request.Owner;
    }

    /// <summary>Take the answer to a question.</summary>
    /// <param name="reply">What Splunk said.</param>
    /// <param name="requests">The requests that had the numbers when the question went out.</param>
    private void Read(SecurityHttp.Reply reply, Waiting[] requests)
    {
        if (reply.Status is not { } status) return;
        var answer = Parse(reply.Body);
        if (!reply.Accepted)
        {
            // Splunk refuses to answer, so sending again cannot help.
            if (answer?.Code == AckDisabled || status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) GiveUpAll(Explain(status, answer?.Code));
            // Any other refusal can mean that the channel is gone after a restart.
            else foreach (var request in requests) request.Lost = true;
            return;
        }
        // Splunk forgets a number as soon as it has confirmed it.
        var confirmed = requests.ToLookup(request => answer?.Confirmed.Contains(request.Id!.Value) == true);
        if (requests.Length > 0) Confirm(requests[0].Channel, confirmed[true]);
        // A connection broke after these requests or an indexer started again, so it has probably forgotten them.
        foreach (var request in confirmed[false])
            if (request.Breaks != Breaks && request.Copy < MaxCopies) request.Lost = request.Forgotten = true;
    }

    /// <summary>Nobody knows the number of the last request of a channel.</summary>
    private void Abandon(Channel channel)
    {
        // After a restart it is the new number 0. An acknowledgement of 0 then proves nothing about the older request.
        channel.Early.RemoveWhere(static request => request.Id == 0);
        foreach (var request in _waiting.Where(request => request.Channel == channel && request.Id == 0)) request.Lost = request.Forgotten = true;
        Leave(channel);
    }

    /// <summary>Nothing follows on this channel.</summary>
    private void Leave(Channel channel)
    {
        foreach (var lane in new[] { _new, _repeated })
            if (lane.Channel == channel) lane.Channel = new();
    }

    /// <summary>No request of the channel is on its way any more, so it is known who has which number.</summary>
    private void Settle(Channel channel)
    {
        channel.Pending = false;
        Confirm(channel, channel.Early);
        channel.Early.Clear();
    }

    /// <summary>Splunk has confirmed the numbers of these requests of a channel.</summary>
    private void Confirm(Channel channel, IEnumerable<Waiting> requests)
    {
        if (channel.Pending)
        {
            channel.Early.UnionWith(requests);
            return;
        }
        var known = requests.ToLookup(static request => !request.Lost && !request.Done);
        // If a later request has the same number after a restart, the answer can mean either of them. Splunk gives it only
        // once, so the later one goes out again too.
        var doubtful = known[false].Select(static request => request.Id).ToHashSet();
        if (doubtful.Count > 0)
            foreach (var later in _waiting.Where(item => item.Channel == channel && doubtful.Contains(item.Id))) later.Lost = later.Forgotten = true;
        foreach (var request in known[true].Where(static request => !request.Lost))
        {
            Remove(request);
            _confirmed++;
            _confirms = true;
            _probe = null;
            Close(request.Owner);
        }
    }

    private void GiveUpAll(string? problem = null)
    {
        foreach (var request in _waiting.ToArray()) GiveUp(request, problem);
    }

    private void GiveUp(Waiting request, string? problem = null)
    {
        http.Report(problem ?? (request.Id == null ? Explain(HttpStatusCode.OK, null)
            : "accepted security events but did not confirm in time that it indexed them. They can be missing or appear twice."));
        request.Owner.Missing.UnionWith(Positions(Remove(request)));
        Close(request.Owner);
    }

    /// <summary>The request does not wait any more.</summary>
    /// <returns>Its events, which nothing else in the sink holds from now on.</returns>
    private IReadOnlyList<HecEvent> Remove(Waiting request)
    {
        _places.Remove(request, out var place);
        _waiting.Remove(place!);
        _waitingBytes -= request.Bytes;
        return request.Release();
    }

    /// <summary>One request of the batch has its result.</summary>
    private void Close(Delivery delivery)
    {
        if (--delivery.Open > 0) return;
        if (_probe == delivery) _probe = null;
        _batches--;
        delivery.Result.TrySetResult(delivery.Missing);
    }
}
