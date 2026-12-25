using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Super.Siem.Activities.Tests;

/// <summary>
/// A model of the Logs Ingestion API, of Microsoft Entra ID and of a managed identity endpoint on one loopback port, written from
/// Microsoft's documentation. As a proxy it also answers for the real host names, so a job runs with the settings of an
/// operator and nothing leaves this computer. The model checks types strictly, which Azure does not document. A real service can differ.
/// </summary>
internal sealed class AzureServer : IDisposable
{
    internal const string Rule = "dcr-0123456789abcdef0123456789abcdef", Tenant = "contoso.example", Client = "22222222-3333-4444-5555-666666666666";
    internal const string Secret = "synthetic-client-secret", IdentityHeader = "synthetic-identity-header", Token = "synthetic-access-token";
    internal const string Host = "super-abcd.westeurope-1.ingest.monitor.azure.com";
    private static readonly Dictionary<string, string> Columns = JsonNode.Parse(File.ReadAllText(Path.Combine(SecurityTestData.Root, "sentinel", "columns.json")))!
        .AsArray().ToDictionary(column => (string)column!["name"]!, column => (string)column!["type"]!);

    internal sealed record Request(string? Host, string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Sent)
    {
        internal bool IsToken => Path.Contains("/token");
        internal bool IsEvents => Path.StartsWith("/dataCollectionRules/");
        internal byte[] Body => Headers.GetValueOrDefault("Content-Encoding") == "gzip" ? Unzip(Sent) : Sent;
        internal Dictionary<string, string> Form => Encoding.UTF8.GetString(Sent).Split('&').Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => WebUtility.UrlDecode(pair[1]));
    }

    private readonly object _gate = new();
    private readonly List<Request> _requests = [];
    private readonly List<JsonObject> _rows = [];
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly RSA _key = RSA.Create(2048);
    private readonly X509Certificate2 _authority;
    private readonly ConcurrentDictionary<string, X509Certificate2> _certificates = new();

    /// <summary>Answers of the API and of the token endpoints that come before the ordinary ones. An empty text closes the connection.</summary>
    internal ConcurrentQueue<string> Faults { get; } = new();
    internal ConcurrentQueue<string> TokenFaults { get; } = new();
    /// <summary>Whether the identity has the role on the rule.</summary>
    internal bool RoleActive = true;
    /// <summary>File with the certificate authority of the model.</summary>
    internal string Bundle { get; } = Path.GetTempFileName();

    internal AzureServer()
    {
        var request = new CertificateRequest("CN=Super Azure model", _key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        _authority = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-7), DateTimeOffset.UtcNow.AddDays(7));
        File.WriteAllText(Bundle, _authority.ExportCertificatePem());
        _listener.Start();
        Address = $"http://{_listener.LocalEndpoint}";
        _ = Task.Run(async () =>
        {
            try { while (true) _ = HandleAsync(await _listener.AcceptTcpClientAsync()); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { }
        });
    }

    internal string Address { get; }
    internal JsonObject[] Rows { get { lock (_gate) return [.. _rows]; } }
    internal Request[] Requests { get { lock (_gate) return [.. _requests]; } }
    internal Request[] Posts => [.. Requests.Where(request => request.IsEvents)];
    internal Request[] Tokens => [.. Requests.Where(request => request.IsToken)];
    internal IEnumerable<string> Ids => Rows.Select(row => (string)row["EventId"]!);

    internal static string Answer(int status, string json = "", string headers = "") =>
        $"HTTP/1.1 {status} Reply\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(json)}\r\nConnection: close\r\n{headers}\r\n{json}";

    private async Task HandleAsync(TcpClient client)
    {
        using var connection = client;
        try
        {
            Stream stream = client.GetStream();
            var (start, headers) = await ReadHeadAsync(stream);
            string? host = null;
            if (start[0] == "CONNECT")
            {
                host = start[1].Split(':')[0];
                await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray());
                var tls = new SslStream(stream);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificates.GetOrAdd(host, Issue), EnabledSslProtocols = SslProtocols.Tls12
                });
                stream = tls;
                (start, headers) = await ReadHeadAsync(stream);
            }
            var body = new byte[int.Parse(headers.GetValueOrDefault("Content-Length", "0"), CultureInfo.InvariantCulture)];
            await stream.ReadExactlyAsync(body);
            var request = new Request(host, start[0], start[1], headers, body);
            string answer;
            lock (_gate)
            {
                _requests.Add(request);
                answer = (request.IsToken ? TokenFaults : Faults).TryDequeue(out var fault) ? fault : request.IsToken ? Issue(request) : Accept(request);
            }
            await stream.WriteAsync(Encoding.UTF8.GetBytes(answer));
            await stream.FlushAsync();
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or AuthenticationException) { }
    }

    private static async Task<(string[] Start, Dictionary<string, string> Headers)> ReadHeadAsync(Stream stream)
    {
        var head = new List<byte>();
        var next = new byte[1];
        while (head.Count < 4 || !head.TakeLast(4).SequenceEqual("\r\n\r\n"u8.ToArray()))
        {
            if (await stream.ReadAsync(next) == 0) throw new EndOfStreamException();
            head.Add(next[0]);
        }
        var lines = Encoding.ASCII.GetString([.. head]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        return (lines[0].Split(' '), lines.Skip(1).Select(line => line.Split(": ", 2)).ToDictionary(pair => pair[0], pair => pair[1], StringComparer.OrdinalIgnoreCase));
    }

    private string Issue(Request request)
    {
        // App Service sends the end of the token and no lifetime.
        if (request.Path.StartsWith("/msi/token"))
            return request.Headers.GetValueOrDefault("X-IDENTITY-HEADER") != IdentityHeader ? Answer(401)
                : !request.Path.Contains("api-version=2019-08-01") || !request.Path.Contains("resource=https%3A%2F%2Fmonitor.azure.") ? Answer(400)
                : Answer(200, $$"""{"access_token":"{{Token}}","expires_on":"{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}}","token_type":"Bearer"}""");
        if (request.Method != "POST" || request.Path != $"/{Tenant}/oauth2/v2.0/token") return Answer(400, """{"error":"invalid_request"}""");
        var form = request.Form;
        bool known = form["client_id"] == Client && (form.GetValueOrDefault("client_secret") == Secret || form.ContainsKey("client_assertion"));
        if (!known) return Answer(401, """{"error":"invalid_client","error_description":"synthetic-detail of the tenant"}""");
        string cloud = request.Host!["login.".Length..] switch { "microsoftonline.com" => "com", "microsoftonline.us" => "us", _ => "cn" };
        return form["scope"] != $"https://monitor.azure.{cloud}/.default" ? Answer(400, """{"error":"invalid_scope"}""")
            : Answer(200, $$"""{"access_token":"{{Token}}","token_type":"Bearer","expires_in":3599}""");
    }

    private string Accept(Request request)
    {
        static string Error(int status, string code) => Answer(status, $$$"""{"error":{"code":"{{{code}}}","message":"synthetic-detail of the subscription"}}""", $"x-ms-error-code: {code}\r\n");
        if (request.Method != "POST") return Answer(405);
        if (request.Headers.GetValueOrDefault("Authorization") != "Bearer " + Token) return Error(401, "InvalidToken");
        if (request.Path != $"/dataCollectionRules/{Rule}/streams/Custom-SuperSecurity_CL?api-version=2023-01-01") return Error(404, "NotFound");
        if (!RoleActive) return Error(403, "OperationFailed");
        if (request.Headers.GetValueOrDefault("Content-Type") != "application/json") return Error(400, "InvalidContentType");
        if (request.Sent.Length > 1_000_000 || request.Body.Length > 1_000_000) return Error(413, "ContentLengthLimitExceeded");
        JsonArray rows;
        try { rows = JsonNode.Parse(request.Body)!.AsArray(); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return Error(400, "InvalidPayload"); }
        foreach (var row in rows.Select(row => row!.AsObject()))
        {
            foreach (var (name, value) in row)
                if (!Columns.TryGetValue(name, out var type) || !Fits(type, value!)) return Error(400, "InvalidRecord");
            _rows.Add(row);
        }
        return Answer(204);
    }

    private static bool Fits(string type, JsonNode value) => type switch
    {
        "string" => value.GetValueKind() == JsonValueKind.String,
        "datetime" => value.GetValueKind() == JsonValueKind.String && DateTime.TryParse((string)value!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _),
        "long" => value.GetValueKind() == JsonValueKind.Number && value.AsValue().TryGetValue(out long _),
        "real" => value.GetValueKind() == JsonValueKind.Number,
        "boolean" => value.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        _ => type == "dynamic" && value is JsonObject
    };

    private X509Certificate2 Issue(string host)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Azure model", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
        using var leaf = request.Create(_authority, DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(2), RandomNumberGenerator.GetBytes(16));
        using var signed = leaf.CopyWithPrivateKey(key);
        // Schannel needs a key container.
        byte[] pfx = signed.Export(X509ContentType.Pkcs12);
#if NET9_0_OR_GREATER
        return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable);
#else
        return new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.Exportable);
#endif
    }

    private static byte[] Unzip(byte[] body)
    {
        using var result = new MemoryStream();
        using var gzip = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
        gzip.CopyTo(result);
        return result.ToArray();
    }

    public void Dispose()
    {
        _listener.Stop();
        foreach (var certificate in _certificates.Values) certificate.Dispose();
        _authority.Dispose();
        _key.Dispose();
        File.Delete(Bundle);
    }
}
