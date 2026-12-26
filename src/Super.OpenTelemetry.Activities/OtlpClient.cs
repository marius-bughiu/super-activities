using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;

namespace Super.OpenTelemetry.Activities;

/// <summary>Posts encoded requests to one address by the OTLP/HTTP rules for success, retry and size.</summary>
internal sealed class OtlpClient : IDisposable
{
    /// <param name="Error">Why the request was not delivered, or null. Never contains server text, headers or the address.</param>
    /// <param name="Rejected">Records that the collector dropped from a delivered request.</param>
    /// <param name="Refused">The collector found the content of the request wrong and stored nothing of it.</param>
    internal readonly record struct Reply(string? Error, long Rejected = 0, bool Refused = false);

    private const string ProtobufType = "application/x-protobuf";
    private const int MaxReplyBytes = 4 * 1024 * 1024;
    // The first wait and its growth match the official .NET exporter.
    private const double FirstWaitMs = 1000, MaxWaitMs = 5000, Growth = 1.5, MinWaitMs = 100;
    private readonly HttpClient _client;
    private readonly OtlpSettings _settings;

    /// <summary>Takes ownership of the client. Its own timeout bounds each attempt.</summary>
    internal OtlpClient(HttpClient client, OtlpSettings settings)
    {
        _client = client;
        _settings = settings;
        client.DefaultRequestHeaders.UserAgent.Add(new("Super-OTLP-Exporter-Dotnet", OtlpRequest.Version));
    }

    /// <summary>Send one request. The configured timeout covers every attempt and all waits between them.</summary>
    internal async Task<Reply> SendAsync(byte[] body, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(_settings.Timeout);
        long end = Environment.TickCount64 + (long)_settings.Timeout.TotalMilliseconds;
        string error = "did not answer in time";
        if (stop.IsCancellationRequested) return new(error);
        if (_settings.Compress) body = Compress(body);

        for (double wait = FirstWaitMs; ; wait = Math.Min(MaxWaitMs, wait * Growth))
        {
            double pause = wait / 2 * (1 + Random.Shared.NextDouble());
            try
            {
                // The client's own timeout ends with the headers. The answer after them has the same limit.
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
                attempt.CancelAfter(_client.Timeout);
                using var request = Request(body);
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token)
                    .ConfigureAwait(false);
                // Some backends answer 202 or send no body. Any success status means that the server has the data.
                if (response.IsSuccessStatusCode) return await ReadAsync(response, attempt.Token).ConfigureAwait(false);
                error = $"returned HTTP {(int)response.StatusCode}";
                if (response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or
                    HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
                    return new(error, Refused: response.StatusCode == HttpStatusCode.BadRequest);
                pause = Math.Max(MinWaitMs, RetryAfter(response.Headers.RetryAfter) ?? pause);
            }
            catch (HttpRequestException) { error = "could not be reached"; }
            // The client's own timeout ended one attempt. There can be time for another.
            catch (OperationCanceledException) when (!limit.IsCancellationRequested) { error = "did not answer in time"; }
            catch (OperationCanceledException) { return new(error); }

            // Waiting past the limit cannot help. Leave the time to the requests behind this one.
            if (Environment.TickCount64 + pause >= end) return new(error);
            try { await Task.Delay(TimeSpan.FromMilliseconds(pause), limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return new(error); }
        }
    }

    private HttpRequestMessage Request(byte[] body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, _settings.Endpoint) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(ProtobufType);
        if (_settings.Compress) request.Content.Headers.ContentEncoding.Add("gzip");
        foreach (var (name, value) in _settings.Headers) request.Headers.TryAddWithoutValidation(name, value);
        return request;
    }

    private static byte[] Compress(byte[] body)
    {
        using var result = new MemoryStream();
        using (var gzip = new GZipStream(result, CompressionLevel.Fastest)) gzip.Write(body);
        return result.ToArray();
    }

    private static double? RetryAfter(RetryConditionHeaderValue? value) =>
        value?.Delta?.TotalMilliseconds ?? (value?.Date - DateTimeOffset.UtcNow)?.TotalMilliseconds;

    private static async Task<Reply> ReadAsync(HttpResponseMessage response, CancellationToken token)
    {
        // A wrong address often leads to a sign-in page, which also has the status 200. Some backends confirm
        // in JSON or plain text, so any other type is a success, as in the official exporters.
        var type = response.Content.Headers.ContentType?.MediaType;
        if (Is(type, "text/html")) return new("answered with a web page");
        const string invalid = "sent an invalid answer";
        using var body = new MemoryStream();
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[4096];
            for (int read; (read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0;)
            {
                if (body.Length + read > MaxReplyBytes) return new("sent too long an answer");
                body.Write(buffer, 0, read);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            // The status already confirmed the delivery. The missing part could have named rejected records.
            return new(Is(type, ProtobufType) ? invalid : null);
        }
        bool valid = OtlpReply.TryRead(body.GetBuffer().AsSpan(0, (int)body.Length), out long rejected);
        return valid || !Is(type, ProtobufType) ? new(null, rejected) : new(invalid);
    }

    private static bool Is(string? type, string expected) => string.Equals(type, expected, StringComparison.OrdinalIgnoreCase);

    public void Dispose() => _client.Dispose();
}
