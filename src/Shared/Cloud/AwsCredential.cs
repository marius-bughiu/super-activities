using System.Globalization;
using System.Text;

namespace Super.Shared;

/// <summary>An access key, or the keys of the role of an EC2 instance from its metadata service (IMDSv2).</summary>
internal sealed class AwsCredential
{
    // https://docs.aws.amazon.com/AWSEC2/latest/UserGuide/instance-metadata-security-credentials.html
    private const string Metadata = "http://169.254.169.254/latest/";
    private readonly HttpClient? _identity;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AwsKeys? _keys;
    private DateTime _expires;

    internal AwsCredential(AwsKeys keys) => (_keys, _expires) = (keys, DateTime.MaxValue);

    internal AwsCredential(HttpClient identity) => _identity = identity;

    internal Func<DateTime> UtcNow { get; init; } = static () => DateTime.UtcNow;

    internal async Task SignAsync(HttpRequestMessage request, string region, string service, CancellationToken cancellation)
    {
        byte[] body = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
        AwsSignature.Sign(request, body, await KeysAsync(cancellation).ConfigureAwait(false), region, service, UtcNow());
    }

    /// <summary>Sign a request without reading its body, whose SHA-256 the caller has in hexadecimal digits.</summary>
    internal async Task SignAsync(HttpRequestMessage request, string payload, string region, string service, CancellationToken cancellation) =>
        AwsSignature.Sign(request, payload, await KeysAsync(cancellation).ConfigureAwait(false), region, service, UtcNow());

    private async Task<AwsKeys> KeysAsync(CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            // AWS has new keys at least five minutes before the old ones end.
            if (_keys != null && (_identity == null || UtcNow() < _expires.AddMinutes(-4))) return _keys;
            string token = await ReadAsync(HttpMethod.Put, "api/token", "X-aws-ec2-metadata-token-ttl-seconds", "300").ConfigureAwait(false);
            const string header = "X-aws-ec2-metadata-token", path = "meta-data/iam/security-credentials/";
            string role = (await ReadAsync(HttpMethod.Get, path, header, token).ConfigureAwait(false)).Split('\n')[0].Trim();
            using var document = System.Text.Json.JsonDocument.Parse(
                await ReadAsync(HttpMethod.Get, path + Uri.EscapeDataString(role), header, token).ConfigureAwait(false));
            string Text(string name) => document.RootElement.GetProperty(name).GetString()!;
            _expires = DateTime.Parse(Text("Expiration"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            return _keys = new(Text("AccessKeyId"), Text("SecretAccessKey"), Text("Token"));
        }
        finally { _gate.Release(); }

        async Task<string> ReadAsync(HttpMethod method, string path, string header, string value)
        {
            using var request = new HttpRequestMessage(method, Metadata + path);
            request.Headers.Add(header, value);
            return Encoding.UTF8.GetString(await CloudJson.ReadAsync(_identity!, request, cancellation).ConfigureAwait(false));
        }
    }
}
