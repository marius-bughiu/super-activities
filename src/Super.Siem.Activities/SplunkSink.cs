using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Super.Extensions;

namespace Super.Siem.Activities;

/// <summary>
/// Sends records to the Splunk HTTP Event Collector as well as a limited time and memory allow. A request is repeated
/// when nobody knows whether Splunk has it, so a record can also arrive twice. Every copy of it has the same event_id.
/// </summary>
internal sealed partial class SplunkSink(SplunkSettings settings, SecurityHttp http, SplunkSink.Limits? limits = null) : IConfirmingSink, IDisposable
{
    /// <param name="Batch">Time for all attempts to deliver one batch.</param>
    /// <param name="Acknowledge">Time to wait for an acknowledgement before the events are sent again.</param>
    /// <param name="FirstPoll">The wait before the first question. It doubles after each one.</param>
    /// <param name="LastPoll">The longest wait between two questions.</param>
    /// <param name="Answer">Time for the answer to a question.</param>
    internal sealed record Limits(TimeSpan Batch, TimeSpan Acknowledge, TimeSpan FirstPoll, TimeSpan LastPoll, TimeSpan Answer);

    internal const string Name = "SecuritySplunk";
    // The service description of Splunk Cloud Platform limits a request to 1 MB. Splunk Enterprise accepts more.
    internal const int MaxRequestBytes = 1_000_000;
    private const int MaxRefusals = 10;
    private const int InvalidData = 6, InvalidIndex = 7, Busy = 9, ChannelMissing = 10, EventMissing = 12, EventBlank = 13, AckDisabled = 14, InvalidFields = 15,
        QueuesFull = 18, AcksUnavailable = 19, BothUnavailable = 20, ShuttingDown = 23, QueueAlmostFull = 24, AcksAlmostFull = 25, QueueFull = 26, AcksFull = 27;
    private static readonly Limits Default = new(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(2),
        TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    private readonly Limits _limits = limits ?? Default;

    internal static SinkOptions Options(TimeSpan flushTimeout) => new()
    {
        DiagnosticName = Name,
        BatchSize = 1024,
        BatchDelay = TimeSpan.FromSeconds(1),
        // Repeating a whole batch would also repeat the events that Splunk has accepted.
        MaxRetries = 0,
        DrainTimeout = flushTimeout
    };

    public async ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        if ((await (await SendAsync(batch, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false)).Count > 0)
            throw new InvalidOperationException("The batch was not fully delivered.");
    }

    public async ValueTask<Task<IReadOnlySet<int>>> SendAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        // After a flush gave up, the pipeline still hands over the remaining batches to count them.
        cancellationToken.ThrowIfCancellationRequested();
        var events = batch.Select((item, position) => settings.Encoder.Encode(item) with { Position = position }).ToArray();
        if (settings.Acknowledge) return await SendAndWatchAsync(events, cancellationToken).ConfigureAwait(false);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_limits.Batch);
        var missing = Positions(events);
        await PostEventsAsync(events, missing, null, limit.Token).ConfigureAwait(false);
        return Task.FromResult<IReadOnlySet<int>>(missing);
    }

    public void Hurry(long until)
    {
        http.Hurry(until);
        // The watcher can hold the lock for a while, and the queue must not wait for it.
        if (until > 0) _askSoon = true;
    }

    private static HashSet<int> Positions(IEnumerable<HecEvent> events) => events.Select(static item => item.Position).ToHashSet();

    /// <param name="events">What to send.</param>
    /// <param name="missing">The positions of the events. Each one that Splunk takes leaves the set. With a shipment, that is not the last word.</param>
    /// <param name="shipment">Set if acknowledgements follow.</param>
    /// <param name="limit">Ends all attempts.</param>
    private async Task PostEventsAsync(IReadOnlyList<HecEvent> events, HashSet<int> missing, Shipment? shipment, CancellationToken limit)
    {
        int refusals = 0, wrongIndexes = 0;
        // Splunk refuses a request with a wrong index, so each index has its own requests. The operator's comes first.
        foreach (var group in events.GroupBy(static item => item.Index).OrderBy(group => group.Key != settings.Encoder.Index))
        {
            // A workflow could name a wrong index with every event and hold back the next batch.
            if (wrongIndexes >= MaxRefusals) return;
            var open = new Queue<IReadOnlyList<HecEvent>>(SecurityHttp.Split(group, static item => item.Json.Length + 1, MaxRequestBytes));
            while (open.TryDequeue(out var part))
            {
                Channel? channel = null;
                int breaks = 0;
                var reply = await PostAsync(settings.Endpoint, Join(part), () =>
                {
                    if (shipment == null) return null;
                    (channel, breaks) = Begin(shipment.Lane);
                    return channel.Id;
                }, limit, failed: answered => { if (channel != null) Fail(channel, answered); }).ConfigureAwait(false);
                if (reply.Status == null) return;
                var answer = Parse(reply.Body);
                long? code = answer?.Code, id = answer?.AckId;
                if (reply.Accepted)
                {
                    // With the last two codes Splunk takes the events too, but it may refuse the next ones.
                    bool success = code is 0 or QueueAlmostFull or AcksAlmostFull;
                    // Without a readable answer nobody knows whether Splunk has the events. With acknowledgements they go out again.
                    bool taken = shipment == null ? success : answer == null || success && id != null;
                    if (shipment != null) Track(shipment, taken ? part : [], channel!, id, breaks, counted: true);
                    if (taken) missing.ExceptWith(Positions(part));
                    else http.Report(Explain(reply.Status.Value, success ? AckDisabled : null));
                    if (success && code != 0) http.Report(Explain(reply.Status.Value, code));
                    continue;
                }

                http.Report(Explain(reply.Status.Value, code));
                HecEvent[] kept = [], later = [];
                // With these codes Splunk names the first event that it cannot use, counted from zero, and keeps the ones before
                // it. After any other refusal nobody knows about any event of the request.
                bool partly = reply.Status == HttpStatusCode.BadRequest && code is InvalidData or EventMissing or EventBlank or InvalidFields;
                if (partly && answer?.Refused is { } number && number >= 0 && number < part.Count)
                    (kept, later) = ([.. part.Take((int)number)], [.. part.Skip((int)number + 1)]);
                if (shipment != null) Track(shipment, kept, channel!, id, breaks, counted: answer == null || partly && answer.Refused != 0);
                missing.ExceptWith(Positions(kept));
                if (reply.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return;
                if (code == InvalidIndex)
                {
                    wrongIndexes++;
                    break;
                }
                if (later.Length > 0 && ++refusals <= MaxRefusals) open.Enqueue(later);
            }
        }
    }

    /// <param name="address">Where to send the request.</param>
    /// <param name="body">The request before compression.</param>
    /// <param name="channel">Gives each attempt its channel, if it has one.</param>
    /// <param name="limit">Ends all attempts.</param>
    /// <param name="poll">Whether the request is a question.</param>
    /// <param name="failed">Called after each attempt without a final answer. False means that Splunk can have taken the request anyway.</param>
    private Task<SecurityHttp.Reply> PostAsync(Uri address, byte[] body, Func<string?> channel, CancellationToken limit,
        bool poll = false, Action<bool>? failed = null) =>
        http.PostAsync(address, body, settings.Compress, (headers, _) =>
        {
            headers.Authorization = new AuthenticationHeaderValue("Splunk", settings.Token);
            if (channel() is { } id) headers.Add("X-Splunk-Request-Channel", id);
            return Task.CompletedTask;
        }, limit, poll, !settings.Acknowledge ? null : reply =>
        {
            long? code = Parse(reply.Body)?.Code;
            // Splunk stops, or a proxy finds no server. That is the same sign of a restart as a connection that breaks.
            if (code == ShuttingDown || code == null && reply.Status is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable)
                lock (_gate) _restarts++;
            // With these codes Splunk says that it did not take the request. After an internal error it does not know, and a proxy
            // can answer with the same status after it has handed over the request.
            failed?.Invoke(code is Busy or QueuesFull or AcksUnavailable or BothUnavailable or ShuttingDown or QueueFull or AcksFull);
        });

    // Fixed texts only. The codes are listed under "Possible error codes" in the Splunk documentation. Success without
    // one means that the answer is unreadable or comes from something else.
    private static string Explain(HttpStatusCode status, long? code)
    {
        string answer = $"(HTTP {(int)status}{(code == null ? "" : $", code {code}")})";
        return (status, code) switch
        {
            (_, 1 or 2 or 3 or 4 or 21 or 22) or (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, _) =>
                $"refused the token {answer}. Security events are lost. Check Super.Siem.Splunk.Token and whether the token is enabled in Splunk.",
            (_, InvalidIndex) => $"refused an index {answer}. Events for it are lost. Check that it exists and that the token allows it.",
            (_, ChannelMissing) => $"requires acknowledgements for this token {answer}. Security events are lost. " +
                "Set Super.Siem.Splunk.Acknowledge to true or turn the option off for the token.",
            (_, AckDisabled) => "does not acknowledge events for this token. It accepted them, but nothing confirms that it indexed them. " +
                "Turn on indexer acknowledgement for the token or set Super.Siem.Splunk.Acknowledge to false.",
            (_, QueueAlmostFull or AcksAlmostFull) => $"accepted security events but is close to its capacity limit {answer}. " +
                "It can refuse later ones for a while, and Super then repeats them for a limited time.",
            _ when (int)status < 300 => "sent no usable answer to security events. They can be missing. " +
                "Check that Super.Siem.Splunk.Url leads to the HTTP Event Collector and that no proxy answers instead.",
            _ => $"refused security events {answer}. They are lost. Check Super.Siem.Splunk.Url and the version of Splunk."
        };
    }

    private static byte[] Join(IReadOnlyList<HecEvent> events)
    {
        using var body = new MemoryStream();
        foreach (var item in events)
        {
            body.Write(item.Json);
            body.WriteByte((byte)'\n');
        }
        return body.ToArray();
    }

    /// <summary>What an answer says. Splunk leaves out what does not apply.</summary>
    /// <param name="Code">A code from "Possible error codes" in the Splunk documentation.</param>
    /// <param name="AckId">The number of the request.</param>
    /// <param name="Refused">The position of the event that Splunk cannot use.</param>
    /// <param name="Confirmed">The numbers of the requests that are indexed.</param>
    private sealed record Answer(long? Code, long? AckId, long? Refused, IReadOnlySet<long> Confirmed);

    /// <summary>Read the whole answer at once, so that damaged JSON causes no exception later.</summary>
    /// <returns>Null if the answer is none of a collector.</returns>
    private static Answer? Parse(byte[] body)
    {
        try
        {
            using var json = JsonDocument.Parse(Encoding.UTF8.GetString(body));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var confirmed = new HashSet<long>();
            if (root.TryGetProperty("acks", out var acks) && acks.ValueKind == JsonValueKind.Object)
                foreach (var ack in acks.EnumerateObject())
                {
                    if (!long.TryParse(ack.Name, NumberStyles.None, CultureInfo.InvariantCulture, out long id)) continue;
                    // The last one counts if a name appears twice, as for the values below.
                    if (ack.Value.ValueKind == JsonValueKind.True) confirmed.Add(id);
                    else confirmed.Remove(id);
                }
            return new(Number("code"), Number("ackId"), Number("invalid-event-number"), confirmed);

            long? Number(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt64(out long number) ? number : null;
        }
        // Half of an escaped character pair in a name is an InvalidOperationException.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    public void Dispose() => http.Dispose();
}
