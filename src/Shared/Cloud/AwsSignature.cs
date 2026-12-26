using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Super.Shared;

// Never use a record for credentials. Its generated ToString includes the values.
internal sealed class AwsKeys(string id, string secret, string? token)
{
    internal string Id { get; } = id;
    internal string Secret { get; } = secret;
    internal string? Token { get; } = token;
}

// AWS Signature Version 4 for a request whose body has a known digest. It signs every header that the
// request has at this point. https://docs.aws.amazon.com/IAM/latest/UserGuide/reference_sigv-create-signed-request.html
internal static class AwsSignature
{
    internal const string ContentHash = "x-amz-content-sha256";

    internal static string Endpoint(string host, string region) =>
        $"https://{host}.{region}.amazonaws.com{(region.StartsWith("cn-", StringComparison.Ordinal) ? ".cn" : "")}";

    /// <summary>Add the date, the session token and the Authorization header. S3 also needs <see cref="ContentHash"/>.</summary>
    internal static void Sign(HttpRequestMessage request, byte[] body, AwsKeys keys, string region, string service, DateTime utcNow) =>
        Sign(request, Hex(SHA256.HashData(body)), keys, region, service, utcNow);

    /// <summary>The same for a body that is not in memory. Set its length on the content first.</summary>
    internal static void Sign(HttpRequestMessage request, string payload, AwsKeys keys, string region, string service, DateTime utcNow)
    {
        string time = utcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture), date = time[..8];
        request.Headers.Add("x-amz-date", time);
        if (keys.Token != null) request.Headers.Add("x-amz-security-token", keys.Token);
        if (service == "s3") request.Headers.Add(ContentHash, payload);

        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["host"] = request.RequestUri!.Authority };
        foreach (var (name, values) in request.Headers.NonValidated.Concat(request.Content?.Headers.NonValidated.ToArray() ?? []))
            headers[name.ToLowerInvariant()] = Regex.Replace(string.Join(",", values.Select(value => value.Trim())), " +", " ");
        string signed = string.Join(';', headers.Keys), scope = $"{date}/{region}/{service}/aws4_request";
        string canonical = string.Join('\n', request.Method.Method, Path(request.RequestUri), Query(request.RequestUri),
            string.Concat(headers.Select(header => $"{header.Key}:{header.Value}\n")), signed, payload);
        string text = string.Join('\n', "AWS4-HMAC-SHA256", time, scope, Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));

        byte[] key = Encoding.UTF8.GetBytes("AWS4" + keys.Secret);
        foreach (string part in new[] { date, region, service, "aws4_request" }) key = Mac(key, part);
        request.Headers.TryAddWithoutValidation("Authorization",
            $"AWS4-HMAC-SHA256 Credential={keys.Id}/{scope}, SignedHeaders={signed}, Signature={Hex(Mac(key, text))}");
    }

    // Encode each part once, as S3 expects. Other services encode a path twice. Super calls them only at their root.
    private static string Path(Uri uri) =>
        string.Join('/', uri.AbsolutePath.Split('/').Select(part => Uri.EscapeDataString(Uri.UnescapeDataString(part))));

    private static string Query(Uri uri) => string.Join('&', uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(pair => pair.Split('=', 2)).Select(pair => (Name: Encode(pair[0]), Value: Encode(pair.Length == 2 ? pair[1] : "")))
        .OrderBy(pair => pair.Name, StringComparer.Ordinal).ThenBy(pair => pair.Value, StringComparer.Ordinal)
        .Select(pair => $"{pair.Name}={pair.Value}"));

    private static string Encode(string text) => Uri.EscapeDataString(Uri.UnescapeDataString(text));

    private static byte[] Mac(byte[] key, string text) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));

    private static string Hex(byte[] value) => Convert.ToHexString(value).ToLowerInvariant();
}
