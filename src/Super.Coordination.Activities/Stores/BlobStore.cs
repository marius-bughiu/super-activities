using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Super.Coordination.Activities;

/// <summary>
/// Leases on empty blobs in one Azure Storage container. The service counts their time. Three REST calls
/// are enough, so this package needs no Azure SDK.
/// </summary>
internal sealed class BlobStore : ICoordinationStore
{
    // All scopes share its connections. Without a propagator it creates no trace, which would contain the
    // token. The lifetime makes it look up the address of the service again.
    private static readonly SocketsHttpHandler Shared = new()
    {
        AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };

    private readonly Uri _container;
    private readonly HttpClient _client;
    private Task _late = Task.CompletedTask;

    internal BlobStore(string connection, HttpMessageHandler? handler = null)
    {
        // The token in the URL is the credential, so it must not travel unencrypted. Emulators run locally.
        if (!Uri.TryCreate(connection, UriKind.Absolute, out _container!) || _container.AbsolutePath == "/" ||
            !_container.Query.Contains("sig=") ||
            _container.Scheme != Uri.UriSchemeHttps && !(_container.Scheme == Uri.UriSchemeHttp && _container.IsLoopback))
            throw new CoordinationStoreException("Azure Blob needs the HTTPS URL of a container with a SAS token.");
        _client = new HttpClient(handler ?? Shared, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(5) };
    }

    // Each request stands alone.
    public Task ConnectAsync(CancellationToken cancellation) => Task.CompletedTask;

    public async Task<ILease?> TryAcquireAsync(LeaseRequest request, CancellationToken cancellation, Action? sending = null)
    {
        // The service counts whole seconds. The time to stop the body follows from what it was told.
        var duration = TimeSpan.FromSeconds(Math.Floor(request.Duration.TotalSeconds));
        // A lock has one blob and a semaphore has one per holder. The random first blob spreads the holders.
        var first = Random.Shared.Next(request.Permits);
        for (var tried = 0; tried < request.Permits; tried++)
        {
            var lease = new BlobLease(this, $"{request.Key.Replace(':', '/')}/{(first + tried) % request.Permits}", duration);
            try { if (await lease.AcquireAsync(cancellation, sending).ConfigureAwait(false)) return lease; }
            catch
            {
                // The service may have granted the lease without telling us. Do not leave it to its expiry.
                _late = Task.WhenAll(_late, lease.ReleaseAsync(CancellationToken.None));
                throw;
            }
        }
        return null;
    }

    // It would need several requests per change and a token that can also read. Nothing would delete old records.
    public Task<RecordAnswer> AskAsync(RecordRequest request, CancellationToken cancellation, Action? sending = null) =>
        throw new CoordinationStoreException(StepKey.NoBlobs);

    /// <summary>True for success and false for a refusal, with the error code of the service.</summary>
    private async Task<(bool Done, string? Code)> PutAsync(string blob, string? operation, CancellationToken cancellation,
        params (string Name, string Value)[] headers)
    {
        var url = new UriBuilder(_container) { Path = $"{_container.AbsolutePath.TrimEnd('/')}/{blob}" };
        if (operation is not null) url.Query = $"comp={operation}&{_container.Query[1..]}";
        using var request = new HttpRequestMessage(HttpMethod.Put, url.Uri);
        request.Headers.Add("x-ms-version", "2021-12-02");
        foreach (var (name, value) in headers) request.Headers.Add(name, value);
        try
        {
            using var response = await _client.SendAsync(request, cancellation).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return (true, null);
            var code = response.Headers.TryGetValues("x-ms-error-code", out var values) &&
                Regex.Match(values.First(), "^[A-Za-z]+$") is { Success: true } known ? known.Value : null;
            // An existing or missing blob and another holder answer the question. Everything else is a problem
            // to report, such as a container that is being deleted.
            return response.StatusCode == HttpStatusCode.PreconditionFailed || code is "BlobAlreadyExists" or "BlobNotFound" ||
                code?.StartsWith("Lease", StringComparison.Ordinal) == true
                ? (false, code)
                : throw new CoordinationStoreException($"Azure Storage rejected the request ({(int)response.StatusCode}{(code is null ? "" : " " + code)}).");
        }
        // Messages from the client can name the account.
        catch (HttpRequestException ex)
        {
            var cause = ex.InnerException is SocketException socket ? $"{socket.SocketErrorCode}" : (ex.InnerException ?? ex).GetType().Name;
            throw new CoordinationStoreException($"Cannot connect to Azure Storage ({cause}).");
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new CoordinationStoreException("Azure Storage did not answer in time.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Disposing the client cancels its requests. Its timeout limits this wait.
        try { await _late.ConfigureAwait(false); }
        catch (Exception) { }
        _client.Dispose();
    }

    private sealed class BlobLease(BlobStore store, string blob, TimeSpan duration) : ILease
    {
        private readonly string _holder = Guid.NewGuid().ToString();

        public TimeSpan Validity => duration;
        public TimeSpan Interval => duration / 3;

        internal async Task<bool> AcquireAsync(CancellationToken cancellation, Action? sending)
        {
            var (done, code) = await AskAsync().ConfigureAwait(false);
            if (code != "BlobNotFound") return done;
            // The first job creates the blob. It stays, so later jobs need one request less.
            await store.PutAsync(blob, null, cancellation, ("x-ms-blob-type", "BlockBlob"), ("If-None-Match", "*")).ConfigureAwait(false);
            return (await AskAsync().ConfigureAwait(false)).Done;

            Task<(bool Done, string? Code)> AskAsync()
            {
                sending?.Invoke();
                return store.PutAsync(blob, "lease", cancellation, ("x-ms-lease-action", "acquire"),
                    ("x-ms-lease-duration", ((int)duration.TotalSeconds).ToString(CultureInfo.InvariantCulture)),
                    ("x-ms-proposed-lease-id", _holder));
            }
        }

        // The service also renews an expired lease that nobody replaced. No other job can have entered then.
        public Task<bool> RenewAsync(CancellationToken cancellation) => ChangeAsync("renew", cancellation);
        public Task<bool> ReleaseAsync(CancellationToken cancellation) => ChangeAsync("release", cancellation);

        private async Task<bool> ChangeAsync(string action, CancellationToken cancellation) =>
            (await store.PutAsync(blob, "lease", cancellation, ("x-ms-lease-action", action), ("x-ms-lease-id", _holder))
                .ConfigureAwait(false)).Done;
    }
}
