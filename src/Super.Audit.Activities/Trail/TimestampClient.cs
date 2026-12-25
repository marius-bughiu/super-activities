using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using Super.Shared;

namespace Super.Audit.Activities;

/// <summary>
/// Asks an RFC 3161 time-stamping authority to confirm when a signature existed. The token has a signature of
/// its own, so the address can use plain HTTP, as most public authorities do.
/// </summary>
internal sealed class TimestampClient
{
    private readonly HttpClient _client;
    private readonly Uri _address;

    internal TimestampClient(HttpClient client, string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") ||
            url.UserInfo.Length > 0 || url.Fragment.Length > 0) throw new FormatException("Supply an HTTP or HTTPS address.");
        (_client, _address) = (client, url);
    }

    internal async Task<byte[]> StampAsync(byte[] digest, CancellationToken cancellation)
    {
        var nonce = RandomNumberGenerator.GetBytes(16);
        // Ask for the certificate, so that the token can be checked without the authority.
        var query = Rfc3161TimestampRequest.CreateFromHash(digest, HashAlgorithmName.SHA256, nonce: nonce, requestSignerCertificates: true);
        using var request = new HttpRequestMessage(HttpMethod.Post, _address) { Content = new ByteArrayContent(query.Encode()) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/timestamp-query");
        byte[] reply = await CloudJson.ReadAsync(_client, request, cancellation).ConfigureAwait(false);
        // This checks the nonce, the digest and the signature of the token. It does not check who signed it.
        return query.ProcessResponse(reply, out _).AsSignedCms().Encode();
    }
}
