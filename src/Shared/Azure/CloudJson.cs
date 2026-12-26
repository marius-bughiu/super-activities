using System.Net.Http.Headers;
using System.Text.Json;

namespace Super.Shared;

/// <summary>An answer without a success. HttpRequestException alone has no place for the wait.</summary>
internal sealed class CloudRefusal(string message, HttpResponseMessage response) : HttpRequestException(message, null, response.StatusCode)
{
    /// <summary>How long the service wants to be left alone, if it says so.</summary>
    internal TimeSpan? RetryAfter { get; } = OAuthEndpoint.RetryAfter(response);
}

/// <summary>Small JSON calls. An error names the status only, because a body can repeat account details.</summary>
internal static class CloudJson
{
    private const int Limit = 128 * 1024;

    internal static ByteArrayContent Content(object body, string type)
    {
        var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return content;
    }

    internal static async Task<JsonElement> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken cancellation)
    {
        using var document = JsonDocument.Parse(await ReadAsync(client, request, cancellation).ConfigureAwait(false));
        return document.RootElement.Clone();
    }

    internal static async Task<byte[]> ReadAsync(HttpClient client, HttpRequestMessage request, CancellationToken cancellation)
    {
        // The client's own timeout ends with the headers.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(client.Timeout);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new CloudRefusal("The service rejected the request.", response);
        using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        var body = new MemoryStream();
        var buffer = new byte[8192];
        for (int count; (count = await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0;)
        {
            if (body.Length + count > Limit) throw new InvalidOperationException("The service sent too much.");
            body.Write(buffer, 0, count);
        }
        return body.ToArray();
    }
}
