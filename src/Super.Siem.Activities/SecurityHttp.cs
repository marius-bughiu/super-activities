using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using Super.Extensions;
using Super.Shared;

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
    /// <param name="Status">The status of the final answer, or null if there was none, because the time ended or no credential exists.</param>
    /// <param name="Body">The whole answer, or nothing if it was too long.</param>
    internal readonly record struct Reply(HttpStatusCode? Status, byte[] Body)
    {
        internal bool Accepted => (int?)Status is >= 200 and < 300;
    }

    /// <summary>There is no credential for the request, so it was not sent.</summary>
    /// <param name="problem">A fixed text that follows the name of the destination.</param>
    /// <param name="transient">Whether a later attempt can get one.</param>
    /// <param name="retryAfter">How long whoever issues it asked to wait.</param>
    internal sealed class CredentialException(string problem, bool transient, TimeSpan? retryAfter = null) : Exception(problem)
    {
        internal bool Transient { get; } = transient;
        internal TimeSpan? RetryAfter { get; } = retryAfter;
    }

    private const double MaxWaitMs = 30_000, MaxRetryAfterMs = 5 * 60_000;
    /// <summary>The longest wait between two attempts while the end of a run waits for them, unless the server asks for more.</summary>
    internal const int HurriedWaitMs = 1000;
    private const int MaxReplyBytes = 256 * 1024;
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);
    // The latest report. Each one follows the one before it.
    private Task _latest = Task.CompletedTask;
    // The wait that a server asked for also holds back other requests. Questions go to another endpoint and wait on their own.
    private readonly long[] _notBefore = new long[2];
    private long _hurryUntil;
    // Ends with the next hint, so that a request in its own wait looks at the time again.
    private TaskCompletionSource _hint = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _breaks;

    /// <summary>How many attempts ended without a connection. A server that restarts breaks at least one.</summary>
    internal int Breaks => Volatile.Read(ref _breaks);

    /// <summary>
    /// Somebody waits for the open requests until this tick count. They get their next attempt soon, because a server that came
    /// back a moment ago would lose them otherwise. With 0 nobody waits any more.
    /// </summary>
    internal void Hurry(long until)
    {
        Volatile.Write(ref _hurryUntil, until);
        Interlocked.Exchange(ref _hint, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    internal bool Hurried => Environment.TickCount64 < Volatile.Read(ref _hurryUntil);

    /// <summary>Wait until the next attempt can start.</summary>
    /// <param name="next">When the request itself wants to start. A hurry brings this forward, but not the time that the server asked for.</param>
    /// <param name="latest">When the attempt before it ended.</param>
    /// <param name="endpoint">The position of the endpoint in <see cref="_notBefore"/>.</param>
    /// <param name="limit">Ends the wait.</param>
    private async Task WaitAsync(long next, long latest, int endpoint, CancellationToken limit)
    {
        while (true)
        {
            // Take the signal before the time, so that a hint in between ends the pause at once.
            var hint = Volatile.Read(ref _hint).Task;
            long own = Hurried ? Math.Min(next, latest + HurriedWaitMs) : next, asked = Volatile.Read(ref _notBefore[endpoint]), now = Environment.TickCount64;
            if (Math.Max(own, asked) <= now) return;
            if (asked >= own)
            {
                // No hint shortens this wait. The server can ask another request for a longer one in the meantime.
                await Task.Delay(TimeSpan.FromMilliseconds(asked - now), limit).ConfigureAwait(false);
                continue;
            }
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(limit);
            await Task.WhenAny(hint, Task.Delay(TimeSpan.FromMilliseconds(own - now), ended.Token)).ConfigureAwait(false);
            // After a hint the timer still runs.
            ended.Cancel();
            limit.ThrowIfCancellationRequested();
        }
    }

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
    /// <param name="addHeaders">Adds the credential to each attempt. It can throw a <see cref="CredentialException"/> with a fixed text.</param>
    /// <param name="limit">Ends all attempts.</param>
    /// <param name="poll">True for a question that the caller stops asking after a while. The end of the limit is then no problem of the server,
    /// and its waits do not hold back other requests.</param>
    /// <param name="failed">Called after each request without a final answer, with its reply. The status is null if no whole one arrived.</param>
    internal async Task<Reply> PostAsync(Uri address, byte[] json, bool compress, Func<HttpRequestHeaders, CancellationToken, Task> addHeaders,
        CancellationToken limit, bool poll = false, Action<Reply>? failed = null)
    {
        if (compress) json = Compress(json);
        string? problem = poll ? null : "did not answer in time";
        int endpoint = poll ? 1 : 0;
        // Only this request waits longer after each failure. Another one can get through.
        long next = 0, latest = 0;
        for (int failures = 1; ; failures++)
        {
            double wait = Math.Min(MaxWaitMs, firstWaitMs * Math.Pow(2, Math.Min(failures - 1, 20))) / 2 * (1 + Random.Shared.NextDouble());
            bool sent = false;
            var refusal = new Reply(null, []);
            try
            {
                await WaitAsync(next, latest, endpoint, limit).ConfigureAwait(false);
                using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new ByteArrayContent(json) };
                request.Content.Headers.ContentType = new("application/json");
                if (compress) request.Content.Headers.ContentEncoding.Add("gzip");
                await addHeaders(request.Headers, limit).ConfigureAwait(false);
                // The client's own timeout ends with the headers. The answer after them has the same limit.
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(limit);
                attempt.CancelAfter(client.Timeout);
                sent = true;
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token).ConfigureAwait(false);
                if (response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError or
                    HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
                    return new(response.StatusCode, await ReadAsync(response, attempt.Token).ConfigureAwait(false));
                problem = $"returned HTTP {(int)response.StatusCode}";
                Hold(endpoint, OAuthEndpoint.RetryAfter(response));
                if (failed != null) refusal = new(response.StatusCode, await ReadAsync(response, attempt.Token).ConfigureAwait(false));
            }
            catch (CredentialException ex) when (ex.Transient)
            {
                problem = ex.Message;
                // Every request needs a credential, so the others wait as well.
                Hold(endpoint, ex.RetryAfter);
            }
            catch (CredentialException ex)
            {
                Report(ex.Message);
                return new(null, []);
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
                if (sent) failed?.Invoke(refusal);
                if (problem != null) ReportFailure(problem);
                return new(null, []);
            }
            if (sent) failed?.Invoke(refusal);
            latest = Environment.TickCount64;
            next = latest + (long)wait;
            // One failure is ordinary while a server restarts.
            if (failures == 2) ReportFailure(problem);
        }
    }

    private void Hold(int endpoint, TimeSpan? asked)
    {
        if (asked is not { } wait) return;
        lock (_notBefore) _notBefore[endpoint] = Math.Max(_notBefore[endpoint], Environment.TickCount64 + (long)Math.Min(MaxRetryAfterMs, wait.TotalMilliseconds));
    }

    private void ReportFailure(string problem) => Report($"{problem}. Super repeats the request for a limited time. Security events can be lost.");

    /// <summary>
    /// Report a problem of the destination, the same one only once. The Robot log can take its time or hang, and neither a
    /// request nor the result of a batch may wait for it.
    /// </summary>
    /// <param name="problem">A fixed text that follows the name of the destination.</param>
    internal void Report(string problem)
    {
        lock (_reported)
            if (_reported.Add(problem))
                _latest = _latest.ContinueWith(_ => log($"{name} {problem}", TraceEventType.Warning), CancellationToken.None,
                    TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Ends when all reports until now are in the log.</summary>
    internal Task Written { get { lock (_reported) return _latest; } }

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

    /// <summary>The run can end with its sinks, so the reports come first. A log that hangs gets only a moment.</summary>
    public void Dispose()
    {
        client.Dispose();
        Task.WaitAny([Written], 1000);
    }
}
