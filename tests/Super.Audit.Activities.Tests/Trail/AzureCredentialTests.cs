using System.Net;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.Shared;
using Xunit;
using static Super.Audit.Activities.Tests.CloudTestData;

namespace Super.Audit.Activities.Tests;

/// <summary>Managed identities and federated tokens of the shared credential. DigestSignerTests covers secrets and certificates.</summary>
public sealed class AzureCredentialTests : IDisposable
{
    private const string Resource = "https://monitor.azure.com", Granted = """{"access_token":"synthetic-token","expires_in":"3600"}""";
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("super-azure-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string FileWith(string name, string text)
    {
        string path = Path.Combine(_folder.FullName, name);
        File.WriteAllText(path, text);
        return path;
    }

    private AzureCredential Managed(HttpMessageHandler service, string? client = null, params (string Name, string Value)[] variables) =>
        new(Profile, new HttpClient(service, disposeHandler: false))
        {
            ClientId = client, ArcFolder = _folder.FullName,
            Variable = name => variables.FirstOrDefault(variable => variable.Name == name).Value
        };

    [Fact]
    public async Task AVirtualMachineAsksItsMetadataService()
    {
        var service = new StubService((200, Granted));
        // One variable alone is no sign of another host.
        Assert.Equal("synthetic-token", await Managed(service, "app id", ("IDENTITY_ENDPOINT", "http://localhost:1/x")).TokenAsync(Resource, default));
        Assert.Equal("GET http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=https%3A%2F%2Fmonitor.azure.com&client_id=app%20id",
            Assert.Single(service.Requests).Line);
        Assert.Equal("true", service.Requests[0].Headers["Metadata"]);
    }

    [Fact]
    public async Task AppServiceGetsItsHeaderAndTheTimeAtWhichTheTokenEnds()
    {
        string Reply(int minutes) => JsonSerializer.Serialize(new { access_token = "token-" + minutes, expires_on = DateTimeOffset.UtcNow.AddMinutes(minutes).ToUnixTimeSeconds().ToString() });
        var service = new StubService((200, Reply(4)), (200, Reply(60)));
        var credential = Managed(service, null, ("IDENTITY_ENDPOINT", "http://127.0.0.1:41000/msi/token"), ("IDENTITY_HEADER", "synthetic-header"));
        Assert.Equal("token-4", await credential.TokenAsync(Resource, default));
        // The first token ends too soon to be used again.
        Assert.Equal("token-60", await credential.TokenAsync(Resource, default));
        Assert.Equal("token-60", await credential.TokenAsync(Resource, default));
        Assert.Equal(2, service.Requests.Count);
        Assert.Equal("GET http://127.0.0.1:41000/msi/token?api-version=2019-08-01&resource=https%3A%2F%2Fmonitor.azure.com", service.Requests[0].Line);
        Assert.Equal("synthetic-header", service.Requests[0].Headers["X-IDENTITY-HEADER"]);
        Assert.False(service.Requests[0].Headers.ContainsKey("Metadata"));
    }

    private static readonly (string, string)[] Arc = [("IDENTITY_ENDPOINT", "http://localhost:40342/metadata/identity/oauth2/token"), ("IMDS_ENDPOINT", "http://localhost:40342")];

    /// <summary>The agent of Azure Arc. It names a file and wants its content.</summary>
    private sealed class ArcAgent(string? challenge, string reply = Granted) : HttpMessageHandler
    {
        internal List<string?> Proofs { get; } = [];
        internal string? Address { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Address = request.RequestUri!.AbsoluteUri;
            Assert.Equal("true", request.Headers.GetValues("Metadata").Single());
            Proofs.Add(request.Headers.NonValidated.TryGetValues("Authorization", out var values) ? values.ToString() : null);
            if (Proofs.Count > 1) return Task.FromResult(new HttpResponseMessage { Content = new StringContent(reply) });
            var first = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            if (challenge != null) first.Headers.TryAddWithoutValidation("WWW-Authenticate", challenge);
            return Task.FromResult(first);
        }
    }

    [Fact]
    public async Task AzureArcGetsTheContentOfTheFileThatItNames()
    {
        var agent = new ArcAgent("Basic realm=" + FileWith("sample.key", "synthetic-proof\n"));
        Assert.Equal("synthetic-token", await Managed(agent, null, Arc).TokenAsync(Resource, default));
        Assert.Equal([null, "Basic synthetic-proof"], agent.Proofs);
        Assert.Equal("http://localhost:40342/metadata/identity/oauth2/token?api-version=2020-06-01&resource=https%3A%2F%2Fmonitor.azure.com", agent.Address);
    }

    // Whoever answers on this port could otherwise ask for any file of the Robot user.
    [Fact]
    public async Task AzureArcCannotAskForAnotherFile()
    {
        FileWith("sample.txt", "private");
        FileWith("large.key", new string('x', 20_000));
        FileWith("binary.key", "a\u0001b");
        var inner = _folder.CreateSubdirectory("inner");
        File.WriteAllText(Path.Combine(inner.FullName, "deep.key"), "private");
        string outside = Path.GetTempFileName();
        try
        {
            string[] challenges = [outside, Path.Combine(_folder.FullName, "sample.txt"), Path.Combine(inner.FullName, "deep.key"),
                Path.Combine(_folder.FullName, "inner", "..", "sample.key"), "sample.key", "", Path.Combine(_folder.FullName, "large.key"),
                Path.Combine(_folder.FullName, "binary.key"), Path.Combine(_folder.FullName, "missing.key")];
            foreach (string? challenge in challenges.Select(path => "Basic realm=" + path).Append("Bearer realm=x").Append(null))
            {
                var agent = new ArcAgent(challenge);
                var error = await Assert.ThrowsAnyAsync<Exception>(() => Managed(agent, null, Arc).TokenAsync(Resource, default));
                Assert.Equal([null], agent.Proofs);
                Assert.DoesNotContain(_folder.FullName, error.Message);
                Assert.False(AzureCredential.IsTransient(error));
            }
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public async Task AzureArcMustStayOnTheMachineAndConfirmTheIdentity()
    {
        var agent = new ArcAgent("Basic realm=" + FileWith("sample.key", "synthetic-proof"));
        await Assert.ThrowsAsync<OAuthFailure>(() => Managed(agent, null, ("IDENTITY_ENDPOINT", "http://192.0.2.1/token"), Arc[1]).TokenAsync(Resource, default));
        Assert.Empty(agent.Proofs);
        Assert.Contains("did not confirm", (await Assert.ThrowsAsync<OAuthFailure>(() => Managed(agent, "app", Arc).TokenAsync(Resource, default))).Message);
        var confirmed = new ArcAgent("Basic realm=" + Path.Combine(_folder.FullName, "sample.key"), """{"access_token":"synthetic-token","expires_in":"3600","client_id":"APP"}""");
        Assert.Equal("synthetic-token", await Managed(confirmed, "app", Arc).TokenAsync(Resource, default));
    }

    [Fact]
    public async Task AFederatedTokenIsReadAgainForEachSignIn()
    {
        string file = FileWith("token", "first.synthetic.token\n");
        // Without a lifetime the reply is used once.
        var service = new StubService((200, """{"access_token":"synthetic-token","token_type":"Bearer"}"""));
        var credential = new AzureCredential(Profile, service.Client) { TenantId = "contoso.example", ClientId = "app", TokenFile = file };
        credential.Validate();
        Assert.Equal("synthetic-token", await credential.TokenAsync(Resource, default));
        File.WriteAllText(file, "second.synthetic.token");
        await credential.TokenAsync(Resource, default);
        Assert.Equal("POST https://login.microsoftonline.com/contoso.example/oauth2/v2.0/token", service.Requests[0].Line);
        Assert.Equal("grant_type=client_credentials&client_id=app&scope=https%3A%2F%2Fmonitor.azure.com%2F.default" +
            "&client_assertion_type=urn%3Aietf%3Aparams%3Aoauth%3Aclient-assertion-type%3Ajwt-bearer&client_assertion=first.synthetic.token", service.Text(0));
        Assert.EndsWith("client_assertion=second.synthetic.token", service.Text(1));
    }

    // Without a length in the headers only the reader can stop.
    [Theory]
    [InlineData(200)]
    [InlineData(503)]
    public async Task AnAnswerThatIsMuchTooLongIsNotRead(int status)
    {
        var body = new Slow(1024 * 1024);
        var error = await Assert.ThrowsAsync<OAuthFailure>(() => Federated(status, body).TokenAsync(Resource, default));
        Assert.Equal(status == 503, error.Transient);
        Assert.InRange(body.Sent, 1, 2 * OAuthEndpoint.BodyLimit);
    }

    [Fact]
    public async Task AnAnswerThatStopsInTheMiddleEndsWithTheTimeLimit()
    {
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Federated(200, new Slow(10) { Wait = Timeout.Infinite }).TokenAsync(Resource, default));
        Assert.True(AzureCredential.IsTransient(error));
    }

    [Fact]
    public async Task AnAnswerThatBreaksOffIsTriedAgain() => Assert.True(AzureCredential.IsTransient(
        await Assert.ThrowsAsync<HttpRequestException>(() => Federated(200, new Slow(10) { Error = new IOException() }).TokenAsync(Resource, default))));

    private AzureCredential Federated(int status, Slow body) => new(Profile, new HttpClient(new Answer(status, body)) { Timeout = TimeSpan.FromSeconds(2) })
    {
        TenantId = "contoso.example", ClientId = "app", TokenFile = FileWith("token", "first.synthetic.token")
    };

    private sealed class Answer(int status, Stream body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StreamContent(body) });
    }

    private sealed class Slow(int length) : Stream
    {
        internal int Sent { get; private set; }
        internal int Wait { get; init; }
        internal Exception? Error { get; init; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Sent > 0) await Task.Delay(Wait, cancellationToken);
            if (Sent > 0 && Error != null) throw Error;
            int count = Math.Min(buffer.Length, Math.Min(length - Sent, 16 * 1024));
            buffer.Span[..count].Fill((byte)' ');
            Sent += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(null, "Cannot read the file")]
    [InlineData("", "holds no JSON Web Token")]
    [InlineData("synthetic secret\nof something else", "holds no JSON Web Token")]
    public async Task AFileWithoutATokenIsNeverSent(string? text, string reason)
    {
        var service = new StubService((200, Granted));
        string file = text == null ? Path.Combine(_folder.FullName, "missing") : FileWith("token", text);
        var credential = new AzureCredential(Profile, service.Client) { TenantId = "contoso.example", ClientId = "app", TokenFile = file };
        var error = await Assert.ThrowsAsync<OAuthFailure>(() => credential.TokenAsync(Resource, default));
        Assert.Contains(reason, error.Message);
        Assert.DoesNotContain("synthetic", error.Message);
        Assert.False(error.Transient);
        Assert.Empty(service.Requests);
    }

    [Fact]
    public void AFederatedTokenNeedsAnApplicationAndNothingElse()
    {
        AzureCredential With(string? tenant, string? client, string? secret = null) =>
            new(Profile, new StubService().Client) { TenantId = tenant, ClientId = client, Secret = secret, TokenFile = "token" };
        With("contoso.example", "app").Validate();
        Assert.Throws<FormatException>(With(null, "app").Validate);
        Assert.Throws<FormatException>(With("contoso.example", null).Validate);
        Assert.Throws<FormatException>(With("contoso.example", "app", "synthetic-secret").Validate);
    }

    [Theory]
    [InlineData(400, """{"error":"invalid_client"}""", false)]
    [InlineData(400, """{"error":"temporarily_unavailable"}""", true)]
    [InlineData(429, """{"error":"slow"}""", true)]
    [InlineData(429, "<html>", true)]
    [InlineData(503, "<html>", true)]
    [InlineData(500, """{"error":"server_error"}""", true)]
    [InlineData(429, "[]", true)]
    [InlineData(503, "null", true)]
    [InlineData(503, """{"a":1,"a":2}""", true)]
    [InlineData(200, "<html>", false)]
    [InlineData(200, "[]", false)]
    [InlineData(403, "[]", false)]
    [InlineData(404, "<html>", false)]
    public async Task ASignInThatCanWorkLaterIsTransient(int status, string body, bool transient)
    {
        var replies = new OutboundTestServer.Replies((status, body));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var credential = new AzureCredential(Trusting(server), new StubService((500, "")).Client)
        {
            Authority = server.Endpoint.GetLeftPart(UriPartial.Authority), TenantId = "contoso.example", ClientId = "app", Secret = "synthetic-secret"
        };
        var error = await Assert.ThrowsAsync<OAuthFailure>(() => credential.TokenAsync(Resource, default));
        Assert.Equal(transient, AzureCredential.IsTransient(error));
    }

    /// <summary>A service that is busy and says for how long.</summary>
    private sealed class BusyService(int status, string body, string? retryAfter) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
            if (retryAfter != null) response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
            return Task.FromResult(response);
        }
    }

    [Theory]
    [InlineData("vm", 429, "")]
    [InlineData("arc", 503, "")]
    [InlineData("federated", 429, """{"error":"slow"}""")]
    [InlineData("federated", 429, "[]")]
    [InlineData("federated", 503, "<html>")]
    [InlineData("federated", 503, "large")]
    [InlineData("federated", 500, """{"error":"server_error"}""")]
    public async Task TheWaitThatATokenServiceAsksForIsKept(string kind, int status, string body)
    {
        if (body == "large") body = new string(' ', OAuthEndpoint.BodyLimit + 1);
        async Task<TimeSpan?> Wait(string? retryAfter)
        {
            var service = new BusyService(status, body, retryAfter);
            var credential = kind == "federated"
                ? new AzureCredential(Profile, new HttpClient(service)) { TenantId = "contoso.example", ClientId = "app", TokenFile = FileWith("token", "a.synthetic.token") }
                : Managed(service, null, kind == "arc" ? Arc : []);
            var error = await Assert.ThrowsAnyAsync<Exception>(() => credential.TokenAsync(Resource, default));
            Assert.True(AzureCredential.IsTransient(error));
            return AzureCredential.RetryAfter(error);
        }
        Assert.Equal(TimeSpan.FromSeconds(60), await Wait("60"));
        Assert.InRange((await Wait(DateTimeOffset.UtcNow.AddHours(1).ToString("R")))!.Value, TimeSpan.FromMinutes(50), TimeSpan.FromMinutes(61));
        Assert.Null(await Wait("soon"));
        Assert.Null(await Wait(null));
    }

    [Theory]
    [InlineData(400, false)]
    [InlineData(403, false)]
    [InlineData(404, true)]
    [InlineData(410, true)]
    [InlineData(429, true)]
    [InlineData(500, true)]
    public async Task AMetadataServiceThatStartsIsTransient(int status, bool transient)
    {
        var error = await Assert.ThrowsAnyAsync<HttpRequestException>(() => Managed(new StubService((status, "synthetic-detail"))).TokenAsync(Resource, default));
        Assert.Equal(transient, AzureCredential.IsTransient(error));
        Assert.DoesNotContain("synthetic-detail", error.Message);
    }
}
