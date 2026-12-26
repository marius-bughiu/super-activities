using System.Activities.Statements;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Super.Cli.Trail;
using Super.Extensions.Tests;
using UiPath.Core.Activities;
using Xunit;

namespace Super.Audit.Activities.Tests;

public sealed class TimestampTests : IDisposable
{
    private readonly TimestampAuthority _authority = new();
    private readonly TrailJob _job = new();

    public void Dispose()
    {
        _authority.Dispose();
        _job.Dispose();
    }

    private sealed class Service(Func<byte[], byte[]> reply, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        internal List<(string Line, string? Type)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(($"{request.Method} {request.RequestUri}", request.Content!.Headers.ContentType?.ToString()));
            return new(status) { Content = new ByteArrayContent(reply(await request.Content.ReadAsByteArrayAsync(cancellationToken))) };
        }
    }

    private static TimestampClient Client(HttpMessageHandler service) => new(new HttpClient(service, disposeHandler: false), "http://timestamp.example/tsa");

    private IEnumerable<ChainFinding> Verify(string? ca, Func<string, string>? change = null)
    {
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, string.Concat(_job.Store.Lines.Select(line => (change?.Invoke(line) ?? line) + "\n")));
            var roots = new X509Certificate2Collection();
            if (ca != null) roots.ImportFromPem(ca);
            var verifier = new ChainVerifier([new TrustedKey(_job.Pem)], roots);
            verifier.Verify(ChainFiles.Read(file, default));
            return verifier.Findings;
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void ACheckpointCarriesATokenThatItsAuthorityConfirms()
    {
        var service = new Service(_authority.Reply);
        Assert.Null(_job.Run(new StartProcess(), _job.Settings(timestamps: Client(service))));
        Assert.Equal(("POST http://timestamp.example/tsa", "application/timestamp-query"), Assert.Single(service.Requests));
        Assert.Empty(Verify(_authority.Pem));
        Assert.Empty(Verify(null));
        // Another authority, a missing token and a token for another signature prove nothing.
        using var other = new TimestampAuthority();
        Assert.Equal("timestamp", Assert.Single(Verify(other.Pem)).Kind);
        string token = Convert.ToBase64String(_authority.Token(SHA256.HashData("other"u8)));
        Assert.Equal("timestamp", Assert.Single(Verify(_authority.Pem,
            line => System.Text.RegularExpressions.Regex.Replace(line, "(timestamp_token\":\")[^\"]*", match => match.Groups[1].Value + token))).Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.OK)]
    public void WithoutAnAnswerTheSignedCheckpointIsStillDelivered(HttpStatusCode status)
    {
        Assert.Null(_job.Run(new StartProcess(), _job.Settings(timestamps: Client(new Service(_ => "withheld"u8.ToArray(), status)))));
        Assert.Contains(_job.Messages, message => message.Contains("SUPER-D030"));
        Assert.DoesNotContain(_job.Messages, message => message.Contains("withheld"));
        Assert.Empty(Verify(null));
        Assert.Equal("The signature has no timestamp.", Assert.Single(Verify(_authority.Pem)).Message);
    }

    private sealed class Silent : HttpMessageHandler
    {
        internal int Requests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Requests);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new();
        }
    }

    // An optional service must not hold back the signature, neither during the run nor at its end.
    [Fact]
    public void AnAuthorityThatNeverAnswersCostsTheJobOnlyOneWaitAndNoCheckpoint()
    {
        var root = new Sequence();
        for (int i = 0; i < 300; i++) root.Activities.Add(new StartProcess());
        var service = new Silent();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(_job.Run(root, _job.Settings(records: 50, flush: 6, timestamps: Client(service))));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), clock.Elapsed.ToString());
        Assert.Equal(1, service.Requests);
        Assert.True(_job.Store.Segments.Length > 3);
        Assert.Empty(_job.Spool);
        Assert.Contains(_job.Messages, message => message.Contains("no timestamp"));
        Assert.Empty(Verify(null));
        Assert.All(Verify(_authority.Pem), finding => Assert.Equal("timestamp", finding.Kind));
    }

    // A token can come from a stranger, and its certificate names any address that this stranger wants.
    [Fact]
    public void VerifyNeverDownloadsACertificateThatATokenNames()
    {
        var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        try
        {
            using var authority = new TimestampAuthority($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/issuer.crt");
            Assert.Null(_job.Run(new StartProcess(), _job.Settings(timestamps: Client(new Service(authority.Reply)))));
            Assert.Equal("timestamp", Assert.Single(Verify(authority.Pem)).Kind);
            Assert.False(server.Pending());
        }
        finally { server.Stop(); }
    }

    [Fact]
    public async Task AnAnswerForAnotherQuestionIsRefused()
    {
        byte[] digest = SHA256.HashData("signature"u8);
        await Assert.ThrowsAnyAsync<CryptographicException>(() => Client(new Service(_ => _authority.Reply(digest, [1, 2, 3]))).StampAsync(digest, default));
        await Assert.ThrowsAnyAsync<CryptographicException>(() => Client(new Service(query => _authority.Reply(SHA256.HashData("other"u8), null))).StampAsync(digest, default));
        foreach (var address in new[] { "ftp://timestamp.example", "http://user:x@timestamp.example", "timestamp.example" })
            Assert.Throws<FormatException>(() => new TimestampClient(new HttpClient(), address));
    }
}
