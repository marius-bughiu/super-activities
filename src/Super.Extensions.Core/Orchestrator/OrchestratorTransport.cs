using System.Net;
using System.Text.Json;
using Super.Extensions;

namespace Super.Orchestrator;

/// <summary>A failure without request details, provider exception text or response content.</summary>
public sealed class OrchestratorException : Exception
{
    internal OrchestratorException(string message, HttpStatusCode? statusCode = null) : base(message) =>
        StatusCode = statusCode;

    /// <summary>HTTP response status, when available.</summary>
    public HttpStatusCode? StatusCode { get; }

    /// <summary>The server answered, but with more than the caller accepts.</summary>
    internal bool TooLarge { get; init; }

    internal static OrchestratorException InvalidResponse() =>
        new("Orchestrator returned an unexpected response. Check the deployment and API version.");
}

// Share only the concurrency gate. Client credentials, folder headers, token
// caches and responses must never cross bindings, even for one tenant.
internal sealed class TenantGate
{
    private static readonly Dictionary<string, TenantGate> Active = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _slots = new(4, 4);
    private int _users;

    internal static async Task<T> RunAsync<T>(string tenant, Func<Task<T>> send, CancellationToken cancellation)
    {
        TenantGate gate;
        lock (Active)
        {
            if (!Active.TryGetValue(tenant, out gate!)) Active.Add(tenant, gate = new());
            gate._users++;
        }
        try
        {
            await gate._slots.WaitAsync(cancellation).ConfigureAwait(false);
            try { return await send().ConfigureAwait(false); }
            finally { gate._slots.Release(); }
        }
        finally
        {
            lock (Active)
            {
                if (--gate._users == 0) Active.Remove(tenant);
            }
        }
    }
}

internal sealed class OrchestratorTransport : IDisposable
{
    private readonly HttpClient _api;
    // Without the collector's client certificate. It also reads bucket files, whose store is a third party.
    private readonly HttpClient _identity;
    private readonly int _maxRetries;

    internal OrchestratorTransport(Uri resource, HttpClient api, HttpClient identity, int maxRetries)
    {
        Resource = resource;
        _api = api;
        _identity = identity;
        _maxRetries = maxRetries;
        _api.MaxResponseContentBufferSize = 8 * 1024 * 1024;
        _identity.MaxResponseContentBufferSize = 64 * 1024;
    }

    internal Uri Resource { get; }
    /// <summary>When Orchestrator sent its last successful answer, by its own clock and in whole seconds.</summary>
    internal DateTimeOffset? ServerTime { get; private set; }
    internal Func<DateTimeOffset> UtcNow { get; init; } = () => DateTimeOffset.UtcNow;
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    internal sealed class RetryBudget
    {
        internal int Used;
    }

    // Rebuild each request, including POST content. The tenant permit covers
    // the buffered HTTP exchange only, never token acquisition or retry waits.
    internal async Task<JsonDocument> SendAsync(Func<HttpRequestMessage> request, bool identity,
        CancellationToken cancellation, RetryBudget? budget = null)
    {
        var client = identity ? _identity : _api;
        var endpoint = identity ? "Identity" : "Orchestrator";
        budget ??= new();
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            using var message = request();
            using var response = await TenantGate.RunAsync(Resource.AbsoluteUri,
                () => client.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellation),
                cancellation).ConfigureAwait(false);
            var status = response.StatusCode;
            if (response.IsSuccessStatusCode)
            {
                if (!identity) ServerTime = response.Headers.Date;
                var body = await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
                // The answer to a change can be empty.
                return JsonDocument.Parse(body.Length == 0 && message.Method == HttpMethod.Put ? "null"u8.ToArray() : body);
            }
            if (status != HttpStatusCode.TooManyRequests || budget.Used >= _maxRetries)
                throw new OrchestratorException($"{endpoint} request failed (HTTP {(int)status}).", status);

            var header = response.Headers.RetryAfter;
            if (header == null && response.Headers.Contains("Retry-After"))
                throw new OrchestratorException("Invalid Retry-After header (HTTP 429).", status);
            var wait = header?.Delta ?? (header?.Date - UtcNow()) ?? TimeSpan.FromSeconds(1 << budget.Used);
            budget.Used++;
            if (wait > TimeSpan.FromMinutes(2))
                throw new OrchestratorException("Rate limited beyond the retry window (HTTP 429).", status);
            // Positive jitter also covers sub-millisecond truncation in Task.Delay.
            wait = (wait < TimeSpan.Zero ? TimeSpan.Zero : wait) + TimeSpan.FromMilliseconds(Random.Shared.Next(20, 251));
            await Delay(wait, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Read a file from a store that Orchestrator chose. The address is itself a credential, so no failure may repeat it.
    /// </summary>
    internal async Task<byte[]> DownloadAsync(HttpRequestMessage request, int maxBytes, CancellationToken cancellation)
    {
        // The client's own timeout ends with the headers, because the body is read separately.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(_identity.Timeout);
        using var response = await _identity.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new OrchestratorException($"Bucket file request failed (HTTP {(int)response.StatusCode}).", response.StatusCode);
        if (response.Content.Headers.ContentLength > maxBytes) throw TooLarge();
        using var body = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        using var result = new MemoryStream();
        var buffer = new byte[16 * 1024];
        for (int read; (read = await body.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0;)
        {
            if (result.Length + read > maxBytes) throw TooLarge();
            result.Write(buffer, 0, read);
        }
        return result.ToArray();

        static OrchestratorException TooLarge() => new("The bucket file is larger than the caller accepts.") { TooLarge = true };
    }

    public void Dispose()
    {
        _api.Dispose();
        _identity.Dispose();
    }
}
