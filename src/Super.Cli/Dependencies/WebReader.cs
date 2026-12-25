using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Super.Cli.Dependencies;

/// <summary>A source that cannot answer. The message is safe to print: it names a host and never an address or a credential.</summary>
internal sealed class UnavailableException(string message, HttpStatusCode? status = null) : Exception(message)
{
    internal HttpStatusCode? Status { get; } = status;
}

/// <summary>Headers that only go to the scheme, host and port of one server, also after a redirect.</summary>
internal abstract record ServerCredential(Uri Server)
{
    protected abstract void Add(HttpRequestHeaders headers);

    internal void Apply(HttpRequestMessage request)
    {
        if (Uri.Compare(Server, request.RequestUri, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0)
            Add(request.Headers);
    }
}

/// <summary>User name and password of one feed.</summary>
internal sealed record FeedCredential(Uri Feed, string UserName, string Password) : ServerCredential(Feed)
{
    protected override void Add(HttpRequestHeaders headers) =>
        headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{UserName}:{Password}")));

    // The generated text of a record would print the password.
    public override string ToString() => nameof(FeedCredential);
}

// Bounded reads from servers that may be broken or hostile.
internal sealed class WebReader(HttpClient client)
{
    internal const int MaxJson = 64 * 1024 * 1024;
    private const int Attempts = 3;
    private const int MaxRedirects = 5;

    internal async Task<JsonDocument?> JsonAsync(Uri address, ServerCredential? credential, CancellationToken token, byte[]? body = null)
    {
        using var target = new MemoryStream();
        if (!await DownloadAsync(address, credential, target, MaxJson, token, body)) return null;
        try { return JsonDocument.Parse(target.GetBuffer().AsMemory(0, (int)target.Length), new JsonDocumentOptions { MaxDepth = 64 }); }
        catch (JsonException) { throw new UnavailableException($"{address.IdnHost} did not answer with valid JSON."); }
    }

    /// <summary>Copies the answer to an empty target. False means that the server has nothing at this address.</summary>
    internal async Task<bool> DownloadAsync(Uri address, ServerCredential? credential, Stream target, long limit,
        CancellationToken token, byte[]? body = null)
    {
        for (int attempt = 1; ; attempt++)
        {
            // The timeout of the client ends with the headers. This one also covers a body that never ends.
            using var time = CancellationTokenSource.CreateLinkedTokenSource(token);
            time.CancelAfter(TimeSpan.FromMinutes(5));
            try
            {
                using var response = await SendAsync(address, credential, body, time.Token);
                if (response.StatusCode == HttpStatusCode.NotFound) return false;
                if (response.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError && attempt < Attempts)
                {
                    var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMilliseconds(300 * attempt);
                    await Task.Delay(wait > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : wait, token);
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    throw new UnavailableException($"{address.IdnHost} answered HTTP {(int)response.StatusCode}.", response.StatusCode);
                await using var content = await response.Content.ReadAsStreamAsync(time.Token);
                // nuget.org can compress an answer even when the request does not ask for it.
                await using var plain = response.Content.Headers.ContentEncoding.Contains("gzip", StringComparer.OrdinalIgnoreCase)
                    ? new GZipStream(content, CompressionMode.Decompress) : content;
                await CopyAsync(plain, target, limit, address, time.Token);
                return true;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException
                or OperationCanceledException && !token.IsCancellationRequested)
            {
                if (attempt == Attempts) throw new UnavailableException($"{address.IdnHost} cannot be reached.");
                target.SetLength(0);
                await Task.Delay(300 * attempt, token);
            }
        }
    }

    // The shared handler follows no redirect. A feed may move a download, but only to another https address.
    private async Task<HttpResponseMessage> SendAsync(Uri address, ServerCredential? credential, byte[]? body, CancellationToken token)
    {
        for (int hop = 0; ; hop++)
        {
            RequireSafe(address);
            using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, address);
            credential?.Apply(request);
            request.Headers.AcceptEncoding.ParseAdd("gzip");
            if (body != null) request.Content = new ByteArrayContent(body) { Headers = { ContentType = new("application/json") } };
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } location)
                return response;
            response.Dispose();
            if (body != null || hop == MaxRedirects) throw new UnavailableException($"{address.IdnHost} redirected the request.");
            address = new Uri(address, location);
        }
    }

    private static void RequireSafe(Uri address)
    {
        if (address.Scheme != Uri.UriSchemeHttps && !(address.Scheme == Uri.UriSchemeHttp && address.IsLoopback))
            throw new UnavailableException($"{address.IdnHost} does not use https.");
        if (address.UserInfo.Length != 0)
            throw new UnavailableException($"The address of {address.IdnHost} contains a credential. Move it to the NuGet configuration.");
    }

    private static async Task CopyAsync(Stream source, Stream target, long limit, Uri address, CancellationToken token)
    {
        var buffer = new byte[81920];
        long total = 0;
        int count;
        while ((count = await source.ReadAsync(buffer, token)) > 0)
        {
            if ((total += count) > limit) throw new UnavailableException($"{address.IdnHost} sent more data than expected.");
            await target.WriteAsync(buffer.AsMemory(0, count), token);
        }
    }
}
