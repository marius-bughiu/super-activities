using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;

namespace Super.Siem.Activities;

/// <summary>
/// Sends records to the Splunk HTTP Event Collector. Delivery is at least once: a request is repeated when nobody
/// knows whether Splunk has it. Every copy of a record has the same event_id.
/// </summary>
internal sealed partial class SplunkSink(SplunkSettings settings, SecurityHttp http, SplunkSink.Limits? limits = null) : IConfirmingSink, IDisposable
{
    /// <param name="Batch">Time for all attempts to deliver one batch.</param>
    /// <param name="Acknowledge">Time to wait for an acknowledgement before the events are sent again.</param>
    /// <param name="FirstPoll">The wait before the first question. It doubles after each one.</param>
    /// <param name="LastPoll">The longest wait between two questions.</param>
    /// <param name="Answer">Time for the answer to a question. New events have to wait for it.</param>
    internal sealed record Limits(TimeSpan Batch, TimeSpan Acknowledge, TimeSpan FirstPoll, TimeSpan LastPoll, TimeSpan Answer);

    internal const string Name = "SecuritySplunk";
    // The service description of Splunk Cloud Platform limits a request to 1 MB. Splunk Enterprise accepts more.
    internal const int MaxRequestBytes = 1_000_000;
    private const int MaxRefusals = 10;
    private const int InvalidIndex = 7, ChannelMissing = 10, AckDisabled = 14;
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
        // The pipeline counts whole batches.
        if (!await (await SendAsync(batch, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false))
            throw new InvalidOperationException("The batch was not fully delivered.");
    }

    public async ValueTask<Task<bool>> SendAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        // After a flush gave up, the pipeline still hands over the remaining batches to count them.
        cancellationToken.ThrowIfCancellationRequested();
        var events = batch.Select(settings.Encoder.Encode).ToArray();
        if (settings.Acknowledge) return await SendAndWatchAsync(events, cancellationToken).ConfigureAwait(false);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_limits.Batch);
        return Task.FromResult(await PostEventsAsync(events, null, 1, limit.Token).ConfigureAwait(false));
    }

    /// <summary>False if Splunk does not have every event. With a delivery, acceptance alone is not the last word.</summary>
    private async Task<bool> PostEventsAsync(IReadOnlyList<HecEvent> events, Delivery? delivery, int copy, CancellationToken limit)
    {
        bool complete = true;
        int refusals = 0;
        var refusedIndexes = new HashSet<string?>();
        var open = new Queue<IReadOnlyList<HecEvent>>(SecurityHttp.Split(events, static item => item.Json.Length + 1, MaxRequestBytes));
        while (open.TryDequeue(out var part))
        {
            var rest = part.Where(item => !refusedIndexes.Contains(item.Index)).ToArray();
            if (rest.Length == 0) continue;
            int attempts = 0;
            // The acknowledgement of an attempt without an answer is unknown. On the same channel it could later
            // confirm another request.
            var reply = await PostAsync(settings.Endpoint, Join(rest),
                () => delivery == null ? null : attempts++ == 0 ? _channel : _channel = NewChannel(), limit).ConfigureAwait(false);
            if (reply.Status == null) return false;
            var answer = Parse(reply.Body);
            if (reply.Accepted)
            {
                complete &= delivery == null || Track(delivery, rest, copy, answer);
                continue;
            }

            complete = false;
            refusals++;
            long? code = Number(answer, "code"), bad = Number(answer, "invalid-event-number");
            http.Report(Explain(reply.Status.Value, code));
            if (reply.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return false;
            // Splunk names the first event that it cannot use and keeps the ones before it. Splunk Enterprise 10.6 counts from
            // one for a refused index and from zero otherwise. If another version also counts an index from zero, the event
            // before the refused one goes out twice and nothing is lost.
            long number = (bad ?? -1) - (code == InvalidIndex ? 1 : 0);
            bool known = number >= 0 && number < rest.Length;
            if (!known && code != InvalidIndex) continue;
            int first = known ? (int)number : 0;
            HecEvent[] kept = rest[..first], later = rest[first..];
            // Only without a number for their acknowledgement do the kept events go out again.
            if (delivery == null || first > 0 && Number(answer, "ackId") != null && Track(delivery, kept, copy, answer)) kept = [];

            if (code != InvalidIndex)
            {
                if (refusals <= MaxRefusals) open.Enqueue([.. kept, .. later[1..]]);
                continue;
            }
            if (later.All(item => item.Index == later[0].Index)) refusedIndexes.Add(later[0].Index);
            // One request for each index shows which one is refused. The operator's index comes first and always gets one.
            foreach (var group in kept.Concat(later).Where(item => !refusedIndexes.Contains(item.Index)).GroupBy(item => item.Index)
                .OrderBy(group => group.Key != settings.Encoder.Index).Take(refusals > MaxRefusals ? 1 : MaxRefusals)) open.Enqueue([.. group]);
        }
        return complete;
    }

    private Task<SecurityHttp.Reply> PostAsync(Uri address, byte[] body, Func<string?> channel, CancellationToken limit, bool poll = false) =>
        http.PostAsync(address, body, settings.Compress, headers =>
        {
            headers.Authorization = new AuthenticationHeaderValue("Splunk", settings.Token);
            if (channel() is { } id) headers.Add("X-Splunk-Request-Channel", id);
        }, limit, poll);

    // Fixed texts only. The codes are listed under "Possible error codes" in the Splunk documentation.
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

    private static JsonObject? Parse(byte[] body)
    {
        try { return JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static long? Number(JsonObject? answer, string name) =>
        answer?[name] is JsonValue value && value.TryGetValue(out long number) ? number : null;

    public void Dispose() => http.Dispose();
}
