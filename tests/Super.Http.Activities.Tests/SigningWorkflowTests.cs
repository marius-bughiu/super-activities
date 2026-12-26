using System.Activities;
using System.Activities.Statements;
using System.Net;
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Xunit;

namespace Super.Http.Activities.Tests;

public sealed class SigningWorkflowTests : IDisposable
{
    private const string HttpSettings = "SUPER_EXTENSIONS_OUTBOUND_HTTP", DisableSwitch = "SUPER_DISABLED";
    private const string Issuer = "https://issuer.example.org", Audience = "orders";
    private const string Secret = "synthetic-shared-secret-with-32-bytes-or-more";
    private readonly RSA _key = RSA.Create(2048), _other = RSA.Create(2048);

    public SigningWorkflowTests() => Dispose(false);

    public void Dispose()
    {
        Dispose(true);
        _key.Dispose();
        _other.Dispose();
    }

    private static void Dispose(bool done)
    {
        JwksCache.Shared.Clear();
        Environment.SetEnvironmentVariable(HttpSettings, done ? null : """{"proxyMode":"none"}""");
        Environment.SetEnvironmentVariable(DisableSwitch, null);
    }

    private static string Settings(OutboundTestServer server, int timeout = 10000) =>
        JsonSerializer.Serialize(new { proxyMode = "none", caBundle = server.Bundle, minimumTls = "1.2", requestTimeoutMs = timeout });

    private static void Trust(OutboundTestServer server, int timeout = 10000) => Environment.SetEnvironmentVariable(HttpSettings, Settings(server, timeout));

    private static HttpProfile Profile(OutboundTestServer server) => OutboundHttp.Resolve(new RunConfiguration(
        inputs: new() { [HttpProfile.SettingsKey] = Settings(server) },
        environment: _ => null, machine: () => new Dictionary<string, string>())).Profile;

    private static InArgument<SecureString> Secure(string text) => new(_ => SigningInput.Secure(text));

    private static InArgument<Dictionary<string, string>> Map(string? name = null, string value = "")
    {
        var headers = new Dictionary<string, string>();
        if (name != null) headers.Add(name, value);
        return new(_ => headers);
    }

    private static IDictionary<string, object> Invoke(Activity step) => WorkflowInvoker.Invoke(step, TimeSpan.FromSeconds(30));

    private static string Text(object secure) => new NetworkCredential("", (SecureString)secure).Password;

    private static string Set(params (string Id, RSA Key)[] keys) => JsonSerializer.Serialize(new
    {
        keys = keys.Select(key => new
        {
            kty = "RSA", use = "sig", kid = key.Id, e = "AQAB", n = SecretText.ToBase64Url(key.Key.ExportParameters(false).Modulus!)
        })
    });

    private static string Token(RSA key, string id = "one", string audience = Audience) => JwtToken.Create(JwtAlgorithm.RS256, id, Issuer, "robot",
        audience, null, 300, DateTimeOffset.UtcNow, data => key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

    private static ValidateJwt Validate(string token, string? url = null, string algorithms = "RS256") => new()
    {
        Token = token, AllowedAlgorithms = algorithms, Issuer = Issuer, Audience = Audience, JwksUrl = url, ThrowOnInvalid = false
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CreatesATokenThatValidateAccepts(bool expose)
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(299);
        var created = Invoke(new CreateJwt
        {
            Algorithm = JwtAlgorithm.PS256, Issuer = Issuer, Audience = Audience, Subject = "robot", KeyId = "one",
            ClaimsJson = """{"scope":"read"}""", PrivateKey = Secure(_key.ExportPkcs8PrivateKeyPem()), ExposeToken = expose
        });
        string token = Text(created["Token"]);
        Assert.True(((SecureString)created["Token"]).IsReadOnly());
        Assert.Equal(expose ? token : "", created["PlainTextToken"]);
        Assert.InRange((DateTimeOffset)created["ExpiresAt"], before, DateTimeOffset.UtcNow.AddSeconds(300));

        var step = Validate(token, algorithms: "RS256, PS256");
        step.PublicKey = _key.ExportSubjectPublicKeyInfoPem();
        step.ThrowOnInvalid = null;
        var result = Invoke(step);
        Assert.Equal(true, result["IsValid"]);
        Assert.Equal("", result["FailureReason"]);
        Assert.Contains("\"scope\":\"read\"", (string)result["ClaimsJson"]);
        Assert.Contains("\"kid\":\"one\"", (string)result["HeaderJson"]);
        Assert.Equal(created["ExpiresAt"], result["ExpiresAt"]);
    }

    [Fact]
    public void SignsWithAPfxFile()
    {
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Fixture", curve, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, certificate.Export(X509ContentType.Pfx, "fixture-only"));
            CreateJwt Step(JwtAlgorithm algorithm, string password) => new()
            {
                Algorithm = algorithm, Issuer = Issuer, Audience = Audience, PfxPath = file, PfxPassword = Secure(password)
            };
            var check = Validate(Text(Invoke(Step(JwtAlgorithm.ES256, "fixture-only"))["Token"]), algorithms: "ES256");
            check.PublicKey = curve.ExportSubjectPublicKeyInfoPem();
            Assert.Equal(true, Invoke(check)["IsValid"]);
            Assert.StartsWith("The key does not match the algorithm.",
                Assert.Throws<SignatureSettingsException>(() => Invoke(Step(JwtAlgorithm.RS256, "fixture-only"))).Message);
            var error = Assert.Throws<SignatureSettingsException>(() => Invoke(Step(JwtAlgorithm.ES256, "wrong")));
            Assert.StartsWith("Cannot sign with the certificate.", error.Message);
            Assert.DoesNotContain(file, error.ToString());
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void ASharedSecretWorksWithoutTheSettingsOfTheRun()
    {
        Environment.SetEnvironmentVariable(DisableSwitch, "true");
        var create = new CreateJwt { Algorithm = JwtAlgorithm.HS256, Issuer = Issuer, Audience = Audience, Secret = Secure(Secret) };
        string token = Text(Invoke(create)["Token"]);
        IDictionary<string, object> Check(string secret)
        {
            var check = Validate(token, algorithms: "HS256");
            check.Secret = Secure(secret);
            return Invoke(check);
        }
        Assert.Equal(true, Check(Secret)["IsValid"]);
        var invalid = Check(Secret + "x");
        Assert.Equal(false, invalid["IsValid"]);
        Assert.Equal("No trusted key matches the signature of the token.", invalid["FailureReason"]);
        Assert.Equal("", invalid["ClaimsJson"]);
        Assert.Equal("", invalid["HeaderJson"]);
        Assert.Equal(DateTimeOffset.MinValue, invalid["ExpiresAt"]);
        // The download needs the network settings, so it stops here instead of using others.
        Assert.Contains(DisableSwitch, Assert.Throws<SignatureSettingsException>(() => Invoke(Validate(token, "https://example.invalid/keys"))).Message);
    }

    [Fact]
    public void AnInvalidTokenIsAnErrorByDefault()
    {
        foreach (var choice in new[] { new ValidateJwt().ThrowOnInvalid, null })
        {
            var step = Validate("a.b.c");
            step.PublicKey = _key.ExportSubjectPublicKeyInfoPem();
            step.ThrowOnInvalid = choice;
            Assert.Equal("The text is not a signed JSON Web Token.", Assert.Throws<SignatureRejectedException>(() => Invoke(step)).Message);
        }
    }

    [Fact]
    public void WrongSettingsAreAlwaysAnError()
    {
        string token = Token(_key), pem = _key.ExportSubjectPublicKeyInfoPem();
        void Refuse(Action<ValidateJwt> change)
        {
            var step = Validate(token);
            step.PublicKey = pem;
            change(step);
            Assert.Null(Assert.Throws<SignatureSettingsException>(() => Invoke(step)).InnerException);
        }
        Refuse(step => step.PublicKey = null);
        Refuse(step => step.JwksUrl = "https://example.invalid/keys");
        Refuse(step => step.Secret = Secure(Secret));
        Refuse(step => step.AllowedAlgorithms = "HS256");
        Refuse(step => step.AllowedAlgorithms = "none");
        Refuse(step => step.Issuer = " ");
        Refuse(step => step.Audience = new InArgument<string>(_ => null!));
        Refuse(step => step.ClockToleranceSeconds = 601);
        Refuse(step => step.ClockToleranceSeconds = -1);
        Refuse(step => step.PublicKey = "{}");
        // A key that fits none of the allowed algorithms.
        Refuse(step => step.AllowedAlgorithms = "ES256");
        Refuse(step => { step.PublicKey = Set(("one", _key)); step.AllowedAlgorithms = "ES256, ES384"; });
        Refuse(step => step.PublicKey = Set(("one", _key)).Replace("\"kid\"", "\"alg\":\"PS256\",\"kid\""));
        using var small = RSA.Create(1024);
        Refuse(step => step.PublicKey = small.ExportSubjectPublicKeyInfoPem());
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Refuse(step => { step.PublicKey = curve.ExportSubjectPublicKeyInfoPem(); step.AllowedAlgorithms = "ES256"; });
        Refuse(step => { step.PublicKey = null; step.JwksUrl = "http://example.invalid/keys"; });
        Refuse(step => { step.PublicKey = null; step.JwksUrl = "https://user:password@example.invalid/keys"; });
        // The classic attack: the public key as the shared secret.
        Refuse(step => { step.PublicKey = null; step.AllowedAlgorithms = "HS256"; step.Secret = Secure(pem); });
        Assert.Throws<SignatureSettingsException>(() => Invoke(new CreateJwt { Secret = Secure(Secret), Algorithm = JwtAlgorithm.HS256, LifetimeSeconds = 0 }));
    }

    [Fact]
    public async Task DownloadsTheKeySetOnce()
    {
        var replies = new OutboundTestServer.Replies((200, Set(("one", _key))));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        Trust(server);
        string url = server.Endpoint.AbsoluteUri;
        Assert.Equal(true, Invoke(Validate(Token(_key), url))["IsValid"]);
        Assert.Equal(true, Invoke(Validate(Token(_key), url))["IsValid"]);
        Assert.Equal(false, Invoke(Validate(Token(_other), url))["IsValid"]);
        Assert.Equal("The token is for another audience.", Invoke(Validate(Token(_key, audience: "x"), url))["FailureReason"]);
        Assert.Single(replies.Requests);
        Assert.Equal("GET", server.Method);
        Assert.DoesNotContain(replies.Requests[0].Headers, header => header.StartsWith("Authorization", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AnUnknownKeyCausesOneMoreDownloadAMinute()
    {
        var replies = new OutboundTestServer.Replies((200, Set(("one", _key))), (200, Set(("two", _other))), (200, Set(("three", _key))), (500, "{}"));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var profile = Profile(server);
        var now = DateTimeOffset.UtcNow;
        var cache = new JwksCache { UtcNow = () => now };
        Task<JwtKeySet> Get(JwtKeySet? outdated = null) => cache.GetAsync(server.Endpoint, profile, outdated, CancellationToken.None);

        var first = await Get();
        Assert.Same(first, await Get());
        Assert.Same(first, await Get(first));
        now += JwksCache.RefreshInterval;
        var second = await Get(first);
        Assert.True(second.Knows("two"));
        // Another job that still has the first set gets the second one without a download.
        Assert.Same(second, await Get(first));
        Assert.Same(second, await Get(second));
        Assert.Equal(2, replies.Requests.Count);

        now += JwksCache.Lifetime;
        var third = await Get();
        Assert.True(third.Knows("three"));
        now += JwksCache.RefreshInterval;
        await Assert.ThrowsAsync<SignatureSettingsException>(() => Get(third));
        // The failed attempt counts too, and the set stays in use.
        Assert.Same(third, await Get(third));
        Assert.Equal(4, replies.Requests.Count);
    }

    [Fact]
    public async Task ANewKeyIsFoundButAWrongSignatureOfAKnownKeyIsNot()
    {
        var replies = new OutboundTestServer.Replies((200, Set(("one", _key))), (200, Set(("one", _key), ("two", _other))));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var profile = Profile(server);
        var now = DateTimeOffset.UtcNow;
        var cache = new JwksCache { UtcNow = () => now };
        Task<bool> Verify(string token) => cache.VerifyAsync(JwtToken.Read(token, [JwtAlgorithm.RS256]), server.Endpoint, profile, CancellationToken.None);

        Assert.True(await Verify(Token(_key)));
        now += JwksCache.RefreshInterval;
        Assert.False(await Verify(Token(_other)));
        Assert.Single(replies.Requests);
        Assert.True(await Verify(Token(_other, "two")));
        Assert.False(await Verify(Token(_other, "three")));
        Assert.Equal(2, replies.Requests.Count);
    }

    [Fact]
    public async Task ConcurrentJobsShareOneDownload()
    {
        var replies = new OutboundTestServer.Replies((200, Set(("one", _key))));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var profile = Profile(server);
        var cache = new JwksCache();
        var sets = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => cache.GetAsync(server.Endpoint, profile, null, CancellationToken.None))));
        Assert.Single(replies.Requests);
        Assert.All(sets, set => Assert.Same(sets[0], set));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentJobsShareOneFailure(bool expired)
    {
        var replies = new OutboundTestServer.Replies([.. expired ? [(200, Set(("one", _key)))] : Array.Empty<(int, string)>(), (503, "{}"), (200, Set(("two", _other)))]);
        var (started, answer) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource());
        if (expired) answer.SetResult();
        await using var server = new OutboundTestServer
        {
            Reply = async (stream, headers, token) =>
            {
                started.TrySetResult();
                await answer.Task.WaitAsync(token);
                await replies.Send(stream, headers, token);
            }
        };
        var profile = Profile(server);
        var now = DateTimeOffset.UtcNow;
        var cache = new JwksCache { UtcNow = () => now };
        Task<JwtKeySet> Get(CancellationToken cancellation = default) => cache.GetAsync(server.Endpoint, profile, null, cancellation);
        if (expired)
        {
            Assert.True((await Get()).Knows("one"));
            now += JwksCache.Lifetime;
            (started, answer) = (new(TaskCreationOptions.RunContinuationsAsynchronously), new());
        }

        // Each call runs up to the wait for the first download before it returns its task.
        var jobs = Enumerable.Range(0, 20).Select(_ => Get()).ToArray();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        answer.SetResult();
        foreach (var job in jobs)
            Assert.Contains("HTTP status 503", (await Assert.ThrowsAsync<SignatureSettingsException>(() => job)).Message);
        Assert.Equal(expired ? 2 : 1, replies.Requests.Count);
        // A later job tries again at once.
        Assert.True((await Get()).Knows("two"));
    }

    [Fact]
    public async Task AKnownKeyDoesNotWaitForTheDownloadOfAnother()
    {
        var replies = new OutboundTestServer.Replies((200, Set(("one", _key))), (200, Set(("two", _other))), (200, Set(("two", _other))));
        var (started, answer) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource());
        await using var server = new OutboundTestServer
        {
            Reply = async (stream, headers, token) =>
            {
                if (replies.Requests.Count == 1)
                {
                    started.TrySetResult();
                    await answer.Task.WaitAsync(token);
                }
                await replies.Send(stream, headers, token);
            }
        };
        var profile = Profile(server);
        var now = DateTimeOffset.UtcNow;
        var cache = new JwksCache { UtcNow = () => now };
        Task<JwtKeySet> Get(JwtKeySet? outdated = null, CancellationToken cancellation = default) => cache.GetAsync(server.Endpoint, profile, outdated, cancellation);
        var first = await Get();
        now += JwksCache.RefreshInterval;
        using var stop = new CancellationTokenSource();
        var refresh = Get(first, stop.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Same(first, await Get().WaitAsync(TimeSpan.FromSeconds(20)));
        // A canceled download is no attempt, so the next job does not lose the new key.
        var next = Get(first);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        answer.SetResult();
        var second = await next;
        Assert.NotSame(first, second);
    }

    public static TheoryData<int, string, string> BadAnswers => new()
    {
        { 404, "{}", "HTTP status 404" }, { 302, "{}", "HTTP status 302" }, { 200, "synthetic-text", "no usable" }, { 200, """{"keys":[]}""", "no usable" },
        { 200, new string(' ', JwksCache.BodyLimit + 1), "larger than 256 KB" }
    };

    [Theory]
    [MemberData(nameof(BadAnswers))]
    public async Task ABadAnswerIsAnErrorEvenIfTheAuthorAcceptsInvalidTokens(int status, string body, string reason)
    {
        await using var server = new OutboundTestServer { Reply = new OutboundTestServer.Replies((status, body)).Send };
        Trust(server);
        var error = Assert.Throws<SignatureSettingsException>(() => Invoke(Validate(Token(_key), server.Endpoint.AbsoluteUri)));
        Assert.Contains(reason, error.Message);
        Assert.DoesNotContain("synthetic", error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task RefusesAServerWithoutATrustedCertificate()
    {
        await using var server = new OutboundTestServer(wrongHost: true);
        Trust(server);
        Assert.Contains("trusted certificates", Assert.Throws<SignatureSettingsException>(() =>
            Invoke(Validate(Token(_key), server.Endpoint.AbsoluteUri))).Message);
        Assert.Null(server.Method);
    }

    [Fact]
    public async Task AForgedTokenCausesNoDownload()
    {
        await using var server = new OutboundTestServer();
        Trust(server);
        string header = SecretText.ToBase64Url("""{"alg":"none"}"""u8.ToArray());
        Assert.Equal("The token uses an algorithm that is not allowed.", Invoke(Validate(header + ".e30.", server.Endpoint.AbsoluteUri))["FailureReason"]);
        Assert.Null(server.Method);
    }

    [Fact]
    public async Task CancelStopsADownload()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new OutboundTestServer
        {
            Reply = async (stream, _, token) =>
            {
                started.TrySetResult();
                try { await stream.CopyToAsync(Stream.Null, token); }
                catch (IOException) { }
            }
        };
        Trust(server, timeout: 60000);
        var completed = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(Validate(Token(_key), server.Endpoint.AbsoluteUri)) { Completed = args => completed.TrySetResult(args.CompletionState) };
        app.Run();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        app.Cancel();
        Assert.Equal(ActivityInstanceState.Canceled, await completed.Task.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    private static string Mac(string secret, string text) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    [Fact]
    public void VerifiesAWebhookWithTheClockOfTheRobot()
    {
        const string body = "{\"text\":\"é\"}";
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        IDictionary<string, object> Verify(long time, string? text = body, byte[]? bytes = null, bool? fail = false, int tolerance = 300) => Invoke(new VerifyWebhookSignature
        {
            Preset = WebhookPreset.Stripe, Secret = Secure("new"), PreviousSecret = Secure(Secret), ToleranceSeconds = tolerance,
            BodyText = text == null ? null : new InArgument<string>(text), BodyBytes = bytes == null ? null : new InArgument<byte[]>(_ => bytes),
            Headers = Map("stripe-signature", $"t={time},v1={Mac(Secret, $"{time}.{body}")}"),
            ThrowOnInvalid = fail == null ? null : new InArgument<bool>(fail.Value)
        });
        var valid = Verify(now);
        Assert.Equal(true, valid["IsValid"]);
        Assert.Equal("", valid["FailureReason"]);
        Assert.Equal(true, Verify(now, null, Encoding.UTF8.GetBytes(body))["IsValid"]);
        Assert.Equal(false, Verify(now, null, Encoding.Latin1.GetBytes(body))["IsValid"]);

        Assert.Equal("The timestamp is outside the replay window.", Verify(now - 600)["FailureReason"]);
        Assert.Throws<SignatureRejectedException>(() => Verify(now - 600, fail: true));
        Assert.Throws<SignatureRejectedException>(() => Verify(now - 600, fail: null));
        Assert.Equal(true, Assert.IsType<System.Activities.Expressions.Literal<bool>>(new VerifyWebhookSignature().ThrowOnInvalid!.Expression).Value);
        Assert.Equal(true, Verify(now - 600, tolerance: 3600)["IsValid"]);
    }

    [Fact]
    public void WebhookSettingsWithoutAnEffectAreAnError()
    {
        void Refuse(Action<VerifyWebhookSignature> change)
        {
            VerifyWebhookSignature Step() => new()
            {
                Preset = WebhookPreset.GitHub, Secret = Secure(Secret), BodyText = "x", ThrowOnInvalid = false, Headers = Map()
            };
            Assert.Equal("The header X-Hub-Signature-256 is missing.", Invoke(Step())["FailureReason"]);
            var step = Step();
            change(step);
            Assert.Throws<SignatureSettingsException>(() => Invoke(step));
        }
        Refuse(step => step.BodyText = null);
        Refuse(step => step.BodyBytes = new InArgument<byte[]>(_ => new byte[1]));
        Refuse(step => step.ToleranceSeconds = 0);
        Refuse(step => step.ToleranceSeconds = 86401);
        Refuse(step => step.SignatureHeader = "X-Other");
        Refuse(step => step.SignaturePrefix = "x");
        Refuse(step => step.TimestampHeader = "X-Time");
        Refuse(step => step.SignedContent = "{body}");
        Refuse(step => step.SignatureEncoding = WebhookSignatureEncoding.Base64);
        Refuse(step => step.Hash = WebhookHash.Sha512);
        Refuse(step => step.SecretEncoding = SecretEncoding.Hex);
        Refuse(step => step.Preset = WebhookPreset.Custom);
    }

    [Fact]
    public void SignsAnAwsRequest()
    {
        Dictionary<string, string> Sign(string body, string? method) => Assert.IsType<Dictionary<string, string>>(Invoke(new SignAwsRequest
        {
            Method = method == null ? null : new InArgument<string>(method), Url = "https://sqs.eu-central-1.amazonaws.com/", Region = "eu-central-1",
            Service = "sqs", AccessKeyId = "AKIDEXAMPLE", SecretAccessKey = Secure(Secret), SessionToken = Secure("session"), BodyText = body,
            Headers = Map("X-Amz-Target", "AmazonSQS.ListQueues")
        })["SignedHeaders"]);
        var headers = Sign("{}", "POST");
        Assert.Equal(["Authorization", "X-Amz-Target", "x-amz-date", "x-amz-security-token"], headers.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("SignedHeaders=host;x-amz-date;x-amz-security-token;x-amz-target,", headers["Authorization"]);
        Assert.NotEqual(headers["Authorization"], Sign("{ }", "POST")["Authorization"]);
        Assert.NotEqual(headers["Authorization"], Sign("{}", null)["Authorization"]);
    }

    [Fact]
    public void NoKeyTokenOrBodyReachesTelemetry()
    {
        string token = Token(_key);
        var validate = Validate(token);
        validate.PublicKey = _key.ExportSubjectPublicKeyInfoPem();
        var root = new Sequence
        {
            Activities =
            {
                new WriteLine { Text = "public-control" }, validate,
                new CreateJwt { Algorithm = JwtAlgorithm.HS256, Issuer = "synthetic-issuer", Secret = Secure(Secret), ExposeToken = true },
                new SignAwsRequest
                {
                    Url = "https://synthetic-host.example.org/", Region = "eu-central-1", Service = "sqs", AccessKeyId = "synthetic", SecretAccessKey = Secure(Secret)
                },
                new VerifyWebhookSignature
                {
                    Preset = WebhookPreset.GitHub, Secret = Secure(Secret), BodyText = "synthetic-body", ThrowOnInvalid = false,
                    Headers = Map()
                }
            }
        };
        var observer = new Observer();
        var settings = new RunConfiguration(inputs: new() { [SuperExtensionsSettingKeys.CaptureOutputArguments] = "true" });
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], captureArguments: true, projectSettings: settings).Invoke(TimeSpan.FromSeconds(30));
        Assert.Contains("public-control", observer.Entries);
        Assert.DoesNotContain(observer.Entries, value => value.Contains("synthetic", StringComparison.Ordinal) || value.Contains(token[..20], StringComparison.Ordinal));
    }

    private sealed class Observer : IActivityExtension
    {
        public string Name => "Capture";
        public bool AppliesTo(Activity activity) => true;
        public bool CapturesArguments => true;
        public List<string> Entries { get; } = [];
        public void OnActivityStarted(ExtensionExecutionContext context) => Entries.AddRange(context.Arguments.Values.OfType<string>());
        public void OnActivityClosed(ExtensionExecutionContext context) => Entries.AddRange(context.Arguments.Values.OfType<string>());
    }
}
