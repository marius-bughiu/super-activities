using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Super.Extensions.Tests;

/// <summary>
/// HTTPS on an ephemeral loopback port. In proxy mode the same socket becomes
/// the HTTPS destination after CONNECT. This fixture never forwards traffic.
/// </summary>
internal sealed class OutboundTestServer : IAsyncDisposable
{
    internal const string ServerAuth = "1.3.6.1.5.5.7.3.1";
    internal const string ClientAuth = "1.3.6.1.5.5.7.3.2";
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(30));
    private readonly X509Certificate2 _authority = CreateAuthority();
    private readonly X509Certificate2 _server;
    private readonly bool _requireClient;
    private readonly string? _proxyAuthorization;
    private readonly Task _serve;

    internal sealed class Replies(params (int Code, string Json)[] responses)
    {
        internal List<(string[] Headers, string Body)> Requests { get; } = [];

        internal async Task Send(Stream stream, string[] headers, CancellationToken token)
        {
            var length = headers.FirstOrDefault(h => h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
            var body = new byte[length == null ? 0 : int.Parse(length.Split(':')[1])];
            await stream.ReadExactlyAsync(body, token);
            Requests.Add((headers, Encoding.UTF8.GetString(body)));
            var (code, json) = responses[Requests.Count - 1];
            var bytes = Encoding.UTF8.GetBytes(json);
            var head = $"HTTP/1.1 {code} Reply\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), token);
            await stream.WriteAsync(bytes, token);
        }
    }

    internal Uri Endpoint { get; }
    internal Uri Proxy { get; }
    internal string Bundle { get; }
    internal int Challenges { get; private set; }
    internal int AuthenticatedTunnels { get; private set; }
    internal bool OriginReceivedCredentials { get; private set; }
    internal string? ClientThumbprint { get; private set; }
    internal string? Method { get; private set; }
    internal Func<Stream, string[], CancellationToken, Task>? Reply { get; init; }

    internal OutboundTestServer(bool expired = false, bool wrongHost = false, bool requireClient = false,
        string? proxyAuthorization = null)
    {
        _server = Issue(_authority, ServerAuth, expired, wrongHost ? IPAddress.Parse("127.0.0.2") : IPAddress.Loopback);
        _requireClient = requireClient;
        _proxyAuthorization = proxyAuthorization;
        Bundle = Path.GetTempFileName();
        File.WriteAllText(Bundle, _authority.ExportCertificatePem());
        _listener.Start();
        Endpoint = new Uri($"https://{_listener.LocalEndpoint}/probe");
        Proxy = new Uri($"http://{_listener.LocalEndpoint}/");
        _serve = ServeAsync(_stop.Token);
    }

    internal X509Certificate2 IssueClient() => Issue(_authority, ClientAuth, expired: false, address: null);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _stop.CancelAsync();
            await _serve;
        }
        finally
        {
            _listener.Dispose();
            _stop.Dispose();
            _server.Dispose();
            _authority.Dispose();
            File.Delete(Bundle);
        }
    }

    private async Task ServeAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var client = await _listener.AcceptTcpClientAsync(token);
                try
                {
                    var stream = client.GetStream();
                    if (_proxyAuthorization != null && !await AcceptTunnelAsync(stream, token)) continue;
                    await RespondAsync(stream, token);
                }
                // Negative tests intentionally abort TLS before sending an HTTP request.
                catch (AuthenticationException) { }
                catch (IOException) { }
                catch (SocketException) { }
            }
        }
        // Windows can report a canceled accept as an aborted socket operation.
        catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or SocketException) { }
    }

    private async Task<bool> AcceptTunnelAsync(NetworkStream stream, CancellationToken token)
    {
        var headers = await ReadHeadersAsync(stream, token);
        if (!headers[0].StartsWith("CONNECT ", StringComparison.Ordinal))
            throw new InvalidDataException("Expected a CONNECT request.");
        const string prefix = "Proxy-Authorization: ";
        if (!headers.Any(line => line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            line[prefix.Length..] == _proxyAuthorization))
        {
            Challenges++;
            const string challenge = "HTTP/1.1 407 Proxy Authentication Required\r\n" +
                "Proxy-Authenticate: Basic realm=\"loopback\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(challenge), token);
            return false;
        }
        AuthenticatedTunnels++;
        await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), token);
        return true;
    }

    private async Task RespondAsync(NetworkStream stream, CancellationToken token)
    {
        using var tls = new SslStream(stream);
        var options = new SslServerAuthenticationOptions
        {
            ServerCertificate = _server,
            EnabledSslProtocols = SslProtocols.Tls12,
            ClientCertificateRequired = _requireClient,
            AllowTlsResume = false
        };
        if (_requireClient)
        {
            options.CertificateChainPolicy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                CustomTrustStore = { _authority },
                ApplicationPolicy = { new Oid(ClientAuth) },
                RevocationMode = options.CertificateRevocationCheckMode,
                DisableCertificateDownloads = true
            };
            options.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                certificate != null && errors == SslPolicyErrors.None;
        }
        await tls.AuthenticateAsServerAsync(options, token);
        ClientThumbprint = tls.RemoteCertificate?.GetCertHashString();
        var headers = await ReadHeadersAsync(tls, token);
        Method = headers[0].Split(' ')[0];
        OriginReceivedCredentials |= headers.Any(h => h.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase)
            || h.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase));
        if (Reply != null)
        {
            await Reply(tls, headers, token);
            return;
        }
        await tls.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
    }

    private static async Task<string[]> ReadHeadersAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[8192];
        int length = 0;
        while (length < buffer.Length)
        {
            // Stop at the delimiter even when a POST body shares the TLS record.
            int count = await stream.ReadAsync(buffer.AsMemory(length, 1), token);
            if (count == 0) throw new EndOfStreamException();
            length += count;
            if (buffer.AsSpan(0, length).EndsWith("\r\n\r\n"u8))
                return Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n");
        }
        throw new InvalidDataException("Unexpectedly large request headers.");
    }

    internal static X509Certificate2 CreateAuthority()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN=Super Fixture {Guid.NewGuid():N}", key,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddDays(-7), now.AddDays(7));
    }

    internal static X509Certificate2 Issue(X509Certificate2 authority, string purpose, bool expired, IPAddress? address)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={address?.ToString() ?? "Fixture client"}", key,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new(purpose) }, true));
        if (address != null)
        {
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(address);
            request.CertificateExtensions.Add(names.Build());
        }
        var now = DateTimeOffset.UtcNow;
        using var leaf = request.Create(authority, now.AddDays(-2), now.AddDays(expired ? -1 : 2),
            RandomNumberGenerator.GetBytes(16));
        if (!OperatingSystem.IsWindows()) return leaf.CopyWithPrivateKey(key);

        // Schannel needs a key container. Use the default temporary lifetime, never
        // PersistKeySet, and do not install a certificate in a user or machine store.
        // Tests that write a PFX file need an exportable key.
        using var signed = leaf.CopyWithPrivateKey(key);
        var pfx = signed.Export(X509ContentType.Pkcs12);
        try
        {
#if NET9_0_OR_GREATER
            return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable);
#else
            return new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.Exportable);
#endif
        }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }
}
