using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using Super.Extensions;

namespace Super.Siem.Activities;

/// <summary>
/// Posts the requests of one HTTP destination, also several at a time. It repeats what can succeed later, waits as long
/// as the server asks and reports each problem once per run. A report never contains server text, headers or the address.
/// </summary>
/// <param name="client">A client of the shared outbound HTTP profile. Its own timeout bounds each attempt.</param>
/// <param name="name">Public name of the destination, such as Splunk.</param>
/// <param name="log">Writes to the Robot log of the run.</param>
/// <param name="firstWaitMs">The wait before the first repetition. It doubles up to 30 seconds.</param>
internal sealed class SecurityHttp(HttpClient client, string name, Action<string, TraceEventType> log, double firstWaitMs = 1000) : IDisposable
{
    /// <param name="Status">The status of the final answer, or null if the time limit ended the attempts.</param>
    /// <param name="Body">The whole answer, or nothing if it was too long.</param>
    internal readonly record struct Reply(HttpStatusCode? Status, byte[] Body)
    {
        internal bool Accepted => (int?)Status is >= 200 and < 300;
        /// <summary>The reports about this request, as <see cref="Report"/> returns them.</summary>
        internal IReadOnlyList<Task> Reports { get; init; } = [];
    }

    private const double MaxWaitMs = 30_000, MaxRetryAfterMs = 5 * 60_000;
    private const int MaxReplyBytes = 256 * 1024;
    private readonly Dictionary<string, Task> _reported = new(StringComparer.Ordinal);
    // The latest report. Each one follows the one before it.
    private Task _latest = Task.CompletedTask;
    // The wait that a server asked for also holds back other requests. Questions go to another endpoint and wait on their own.
    private readonly long[] _notBefore = new long[2];
    private int _breaks;

    /// <summary>How many attempts ended without a connection. A server that restarts breaks at least one.</summary>
    internal int Breaks => Volatile.Read(ref _breaks);

    /// <summary>Group items into requests of at most <paramref name="maxBytes"/>. A larger item gets a request of its own.</summary>
    /// <param name="items">Encoded items in their order.</param>
    /// <param name="size">Bytes of one item, including its separator.</param>
    /// <param name="maxBytes">The limit before compression.</param>
    internal static IEnumerable<IReadOnlyList<T>> Split<T>(IEnumerable<T> items, Func<T, int> size, int maxBytes)
    {
        var part = new List<T>();
        int bytes = 0;
        foreach (var item in items)
        {
            int next = size(item);
            if (part.Count > 0 && bytes + next > maxBytes)
            {
                yield return part;
                part = [];
                bytes = 0;
            }
            part.Add(item);
            bytes += next;
        }
        if (part.Count > 0) yield return part;
    }

    /// <summary>Post JSON until the server gives a final answer or <paramref name="limit"/> ends.</summary>
    /// <param name="address">The address without credentials.</param>
    /// <param name="json">The body before compression.</param>
    /// <param name="compress">Whether to use gzip.</param>
    /// <param name="addHeaders">Adds the credential to each attempt.</param>
    /// <param name="limit">Ends all attempts.</param>
    /// <param name="poll">True for a question that the caller stops asking after a while. The end of the limit is then no problem of the server,
    /// and its waits do not hold back other requests.</param>
    /// <param name="failed">Called after each attempt without a final answer. False means that the server can have taken the request anyway.</param>
    internal async Task<Reply> PostAsync(Uri address, byte[] json, bool compress, Action<HttpRequestHeaders> addHeaders,
        CancellationToken limit, bool poll = false, Action<bool>? failed = null)
    {
        if (compress) json = Compress(json);
        string? problem = poll ? null : "did not answer in time";
        int endpoint = poll ? 1 : 0;
        var reports = new List<Task>();
        // Only this request waits longer after each failure. Another one can get through.
        long next = 0;
        for (int failures = 1; ; failures++)
        {
            double wait = Math.Min(MaxWaitMs, firstWaitMs * Math.Pow(2, Math.Min(failures - 1, 20))) / 2 * (1 + Random.Shared.NextDouble());
            bool sent = false, answered = false;
            try
            {
                // The server can ask another request for a longer wait in the meantime.
                while (Math.Max(next, Volatile.Read(ref _notBefore[endpoint])) - Environment.TickCount64 is > 0 and var pause)
                    await Task.Delay((int)pause, limit).ConfigureAwait(false);
                // The client's own timeout ends with the headers. The answer after them has the same limit.
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(limit);
                attempt.CancelAfter(client.Timeout);
                using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new ByteArrayContent(json) };
                request.Content.Headers.ContentType = new("application/json");
                if (compress) request.Content.Headers.ContentEncoding.Add("gzip");
                addHeaders(request.Headers);
                sent = true;
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token).ConfigureAwait(false);
                if (response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError or
                    HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
                    return new(response.StatusCode, await ReadAsync(response, attempt.Token).ConfigureAwait(false)) { Reports = reports };
                problem = $"returned HTTP {(int)response.StatusCode}";
                // These two come from a proxy that knows nothing about the server behind it.
                answered = response.StatusCode is not (HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout);
                var after = response.Headers.RetryAfter;
                double asked = after?.Delta?.TotalMilliseconds ?? (after?.Date - DateTimeOffset.UtcNow)?.TotalMilliseconds ?? 0;
                lock (_notBefore) _notBefore[endpoint] = Math.Max(_notBefore[endpoint], Environment.TickCount64 + (long)Math.Min(MaxRetryAfterMs, asked));
            }
            // Without the whole answer nobody knows what the server did with the request.
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                Interlocked.Increment(ref _breaks);
                problem = ex is IOException ? "broke off its answer"
                    : ex.InnerException is AuthenticationException ? "could not be reached, because the secure connection failed" : "could not be reached";
            }
            // The timeout of one attempt has passed. There can be time for another.
            catch (OperationCanceledException) when (!limit.IsCancellationRequested) { problem = "did not answer in time"; }
            catch (OperationCanceledException)
            {
                if (sent) failed?.Invoke(false);
                if (problem != null) reports.Add(ReportFailure(problem));
                return new(null, []) { Reports = reports };
            }
            failed?.Invoke(answered);
            next = Environment.TickCount64 + (long)wait;
            // One failure is ordinary while a server restarts.
            if (failures == 2) reports.Add(ReportFailure(problem));
        }
    }

    private Task ReportFailure(string problem) => Report($"{problem}. Super repeats the request for a limited time. Security events can be lost.");

    /// <summary>
    /// Report a problem of the destination, the same one only once. The Robot log can take its time or hang, and no request
    /// may wait for it.
    /// </summary>
    /// <param name="problem">A fixed text that follows the name of the destination.</param>
    /// <returns>Ends when the problem is in the log.</returns>
    internal Task Report(string problem)
    {
        lock (_reported)
            return _reported.TryGetValue(problem, out var report) ? report : _reported[problem] = _latest = _latest.ContinueWith(
                _ => log($"{name} {problem}", TraceEventType.Warning), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Wait until the reports are in the log. After <paramref name="stop"/> a log that hangs gets only a moment.</summary>
    internal static async Task WrittenAsync(IEnumerable<Task> reports, CancellationToken stop)
    {
        var written = Task.WhenAll(reports);
        if (written.IsCompleted) return;
        using var limit = new CancellationTokenSource();
        using var ending = stop.Register(static state => ((CancellationTokenSource)state!).CancelAfter(1000), limit);
        try { await written.WaitAsync(limit.Token).ConfigureAwait(false); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
    }

    private static byte[] Compress(byte[] body)
    {
        using var result = new MemoryStream();
        using (var gzip = new GZipStream(result, CompressionLevel.Fastest)) gzip.Write(body);
        return result.ToArray();
    }

    // An answer that is too long is none of a collector and reads as an empty one.
    private static async Task<byte[]> ReadAsync(HttpResponseMessage response, CancellationToken token)
    {
        using var body = new MemoryStream();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[4096];
        for (int read; (read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0;)
        {
            if (body.Length + read > MaxReplyBytes) return [];
            body.Write(buffer, 0, read);
        }
        return body.ToArray();
    }

    public void Dispose() => client.Dispose();
}
