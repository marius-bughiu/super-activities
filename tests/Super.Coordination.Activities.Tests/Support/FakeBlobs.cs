using System.Net;

namespace Super.Coordination.Activities.Tests;

/// <summary>
/// Azure Blob service in memory behind the HTTP client, following the outcome table of the Lease Blob
/// documentation. BackendTests send the same requests to an emulator.
/// </summary>
internal sealed class FakeBlobs : HttpMessageHandler
{
    private readonly Dictionary<string, (string? Holder, DateTime End)> _blobs = [];

    // Runs before the service handles the request. It can throw, block or answer by itself.
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage?>> Receiving { get; set; } =
        (_, _) => Task.FromResult<HttpResponseMessage?>(null);

    /// <summary>Handles requests, but the client waits for the answers until its timeout.</summary>
    internal bool Silent { get; set; }

    internal List<string> Requests { get; } = [];
    internal IReadOnlyDictionary<string, (string? Holder, DateTime End)> Blobs => _blobs;

    internal void Expire()
    {
        foreach (var (name, blob) in _blobs.ToList()) _blobs[name] = blob with { End = DateTime.MinValue };
    }

    internal static HttpResponseMessage Answer(int status, string? code = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status);
        if (code is not null) response.Headers.Add("x-ms-error-code", code);
        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        lock (Requests) Requests.Add($"{request.Method} {request.RequestUri}");
        if (await Receiving(request, cancellation) is { } early) return early;
        var answer = Handle(request);
        // The HTTP client reports its own timeout as a cancellation.
        return Silent ? throw new TaskCanceledException() : answer;
    }

    private HttpResponseMessage Handle(HttpRequestMessage request)
    {
        string? Header(string name) => request.Headers.TryGetValues(name, out var values) ? values.Single() : null;
        lock (_blobs)
        {
            var name = request.RequestUri!.AbsolutePath;
            var exists = _blobs.TryGetValue(name, out var blob);
            var leased = blob.End > DateTime.UtcNow;
            if (!request.RequestUri.Query.StartsWith("?comp=lease&"))
            {
                if (Header("x-ms-blob-type") != "BlockBlob" || Header("If-None-Match") != "*") return Answer(400, "MissingRequiredHeader");
                if (exists) return leased ? Answer(412, "LeaseIdMissing") : Answer(409, "BlobAlreadyExists");
                _blobs[name] = default;
                return Answer(201);
            }
            if (!exists) return Answer(404, "BlobNotFound");
            if (Header("x-ms-lease-action") == "acquire")
            {
                if (leased) return Answer(409, "LeaseAlreadyPresent");
                _blobs[name] = (Header("x-ms-proposed-lease-id"), DateTime.UtcNow.AddSeconds(int.Parse(Header("x-ms-lease-duration")!)));
                return Answer(201);
            }
            if (blob.Holder != Header("x-ms-lease-id")) return Answer(409, "LeaseIdMismatchWithLeaseOperation");
            _blobs[name] = Header("x-ms-lease-action") == "renew" ? blob with { End = DateTime.UtcNow.AddSeconds(15) } : default;
            return Answer(200);
        }
    }
}
