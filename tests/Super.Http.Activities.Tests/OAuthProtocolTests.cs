using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using Super.Shared;
using Xunit;

namespace Super.Http.Activities.Tests;

public sealed class OAuthProtocolTests
{
    private const string Endpoint = "https://issuer.example/tenant/token?realm=A%2Fb";
    private const string DeviceUrl = "https://issuer.example/tenant/device";
    private const string Private = "synthetic-private-value";
    private const string Success = """{"token_type":"bEaReR","access_token":"sample.a_b-4~+/==","expires_in":"90"}""";
    private const string Challenge = """
        {"device_code":"local+device/code","user_code":"ABCD-1234","verification_uri":"https://login.example/check",
         "expires_in":900,"message":"synthetic-private-value","verification_uri_complete":"https://login.example/private"}
        """;
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1_770_000_000);
    private static readonly Guid WorkflowId = Guid.Parse("16a64b37-7c35-4cfd-a9d4-d8093015da00");

    [Fact]
    public async Task BasicEncodesBothHalvesBeforeJoiningAndCountsLatencyAgainstLifetime()
    {
        using var provider = new Provider(_ => Reply(Success)) { Latency = 7 };
        var request = Credentials(client: "id:+ é&", secret: "s &+%:ü");
        var result = await provider.Acquire(request);

        var call = Assert.Single(provider.Calls);
        Assert.Equal(Endpoint, call.Url);
        call.CheckForm(("grant_type", "client_credentials"), ("scope", "read write"));
        Assert.Contains("scope=read+write", call.Form);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes(
            "id%3A%2B+%C3%A9%26:s+%26%2B%25%3A%C3%BC")), call.Authorization);
        Assert.Equal("sample.a_b-4~+/==", result.AccessToken);
        Assert.Equal("read write", result.Scopes);
        Assert.Equal(Start.AddSeconds(90), result.ExpiresAt);
        Assert.Null(result.RefreshToken);
        Assert.DoesNotContain(result.AccessToken, result.ToString());
        Assert.DoesNotContain(request.Secret!, request.ToString());
    }

    [Fact]
    public async Task FormAuthenticationAndRefreshRotationPreserveReservedCharactersAndProviderScope()
    {
        using var provider = new Provider(_ => Reply("""
            {"token_type":"Bearer","access_token":"access","refresh_token":"rotated+&=","scope":"read","expires_in":120}
            """));
        var result = await provider.Acquire(new OAuthRequest
        {
            Endpoint = new(Endpoint), Client = "id +&", Authentication = OAuthClientAuthentication.ClientSecretPost,
            Secret = "secret+&=", Grant = OAuthGrant.RefreshToken, Refresh = "old +&/=", Scopes = "read write"
        });
        var call = Assert.Single(provider.Calls);
        Assert.Null(call.Authorization);
        call.CheckForm(("grant_type", "refresh_token"), ("refresh_token", "old +&/="),
            ("client_id", "id +&"), ("client_secret", "secret+&="), ("scope", "read write"));
        Assert.Equal("access", result.AccessToken);
        Assert.Equal("rotated+&=", result.RefreshToken);
        Assert.Equal("read", result.Scopes);
        Assert.Equal(Start.AddSeconds(120), result.ExpiresAt);
    }

    [Theory]
    [InlineData(OAuthSigningAlgorithm.RS256, "urn:test:audience", "RS256")]
    [InlineData(OAuthSigningAlgorithm.PS256, null, "PS256")]
    public async Task SignedClientAuthenticationIsDistinctFromTheJwtGrant(OAuthSigningAlgorithm signing,
        string? audience, string algorithm)
    {
        using var certificate = Certificate();
        using var provider = new Provider(_ => Reply(Success));
        await provider.Acquire(new OAuthRequest
        {
            Endpoint = new(Endpoint), Client = "app", Grant = OAuthGrant.JwtBearer, Assertion = "grant.payload.test",
            Authentication = OAuthClientAuthentication.PrivateKeyJwt, Thumbprint = certificate.Thumbprint,
            KeyId = "test-key", SigningAlgorithm = signing, Audience = audience
        }, certificate: certificate);

        var call = Assert.Single(provider.Calls);
        Assert.Null(call.Authorization);
        string signed = call.Fields()["client_assertion"];
        call.CheckForm(("grant_type", "urn:ietf:params:oauth:grant-type:jwt-bearer"),
            ("assertion", "grant.payload.test"), ("client_id", "app"),
            ("client_assertion_type", "urn:ietf:params:oauth:client-assertion-type:jwt-bearer"),
            ("client_assertion", signed));
        var parts = signed.Split('.');
        Assert.Equal(3, parts.Length);
        var header = Decode(parts[0]);
        Assert.Equal(algorithm, header.GetProperty("alg"u8).GetString());
        Assert.Equal("test-key", header.GetProperty("kid"u8).GetString());
        var payload = Decode(parts[1]);
        Assert.Equal(audience ?? Endpoint, payload.GetProperty("aud"u8).GetString());
        Assert.Equal("app", payload.GetProperty("iss"u8).GetString());
        Assert.Equal(Start.ToUnixTimeSeconds(), payload.GetProperty("iat"u8).GetInt64());

        static JsonElement Decode(string part) => JsonSerializer.Deserialize<JsonElement>(
            Convert.FromBase64String(part.Replace('-', '+').Replace('_', '/').PadRight((part.Length + 3) / 4 * 4, '=')));
    }

    [Fact]
    public async Task PublicJwtGrantUsesOnlyTheClientIdAndTheSuppliedAssertion()
    {
        using var provider = new Provider(_ => Reply(Success));
        var result = await provider.Acquire(new OAuthRequest
        {
            Endpoint = new(Endpoint), Client = "app", Grant = OAuthGrant.JwtBearer, Assertion = "grant.payload.test",
            Authentication = OAuthClientAuthentication.None
        });
        var call = Assert.Single(provider.Calls);
        Assert.Null(call.Authorization);
        call.CheckForm(("grant_type", "urn:ietf:params:oauth:grant-type:jwt-bearer"),
            ("assertion", "grant.payload.test"), ("client_id", "app"));
        Assert.Empty(result.Scopes);
    }

    [Fact]
    public async Task AnEmptyScopeFromKeycloakIsReportedInsteadOfTheRequestedScopes()
    {
        // Keycloak sends this for a service account without a client scope in the token.
        using var provider = new Provider(_ => Reply("""
            {"access_token":"a.b.c","expires_in":300,"refresh_expires_in":0,"token_type":"Bearer","not-before-policy":0,"scope":""}
            """));
        var result = await provider.Acquire(Credentials());
        Assert.Equal("a.b.c", result.AccessToken);
        Assert.Equal("", result.Scopes);
        Assert.Equal(Start.AddSeconds(300), result.ExpiresAt);
    }

    [Fact]
    public async Task AcceptsEveryVisibleCharacterInATokenAndAMissingLifetime()
    {
        string visible = string.Concat(Enumerable.Range('!', '~' - '!' + 1).Select(c => (char)c));
        using var provider = new Provider(_ => Reply(JsonSerializer.Serialize(
            new { access_token = visible, token_type = "Bearer", issued_at = "1770000000000" })));
        var result = await provider.Acquire(Credentials());
        Assert.Equal(visible, result.AccessToken);
        Assert.Equal("read write", result.Scopes);
        Assert.Null(result.ExpiresAt);
    }

    [Theory]
    [InlineData(401, "invalid_client", "invalid_client")]
    [InlineData(400, "invalid_grant", "invalid_grant")]
    [InlineData(400, "invalid_scope", "invalid_scope")]
    [InlineData(400, "unauthorized_client", "unauthorized_client")]
    [InlineData(400, "invalid_dpop_proof", "requires DPoP")]
    [InlineData(400, "use_dpop_nonce", "requires DPoP")]
    [InlineData(403, "access_denied", "access policy")]
    [InlineData(403, Private, "rejected")]
    [InlineData(400, Private, "rejected")]
    [InlineData(302, "invalid_client", "rejected")]
    [InlineData(503, "invalid_client", "rejected")]
    [InlineData(200, "invalid_grant", "rejected")]
    public async Task FailedGrantsExposeOnlyKnownCodesOnExpectedStatuses(int status, string code, string expected)
    {
        using var provider = new Provider(_ => Error(code, status));
        var error = await Assert.ThrowsAsync<OAuthFailure>(() => provider.Acquire(Credentials()));
        Assert.Contains(expected, error.Message);
        CheckSanitized(error);
        Assert.Single(provider.Calls);
    }

    [Theory]
    [InlineData("""{"error":{"code":403,"message":"synthetic-private-value"}}""")]
    [InlineData("""{"message":"synthetic-private-value"}""")]
    public async Task ARejectionWithoutAnOAuthErrorCodeDoesNotBlameTheConnection(string body)
    {
        using var provider = new Provider(_ => Reply(body, 403));
        var error = await Assert.ThrowsAsync<OAuthFailure>(() => provider.Acquire(Credentials()));
        Assert.Contains("rejected", error.Message);
        CheckSanitized(error);
    }

    [Theory]
    [InlineData(429, "[]", true)]
    [InlineData(503, """{"error":"invalid_client"}""", true)]
    [InlineData(429, """{"error":"synthetic-private-value"}""", true)]
    [InlineData(401, """{"error":"invalid_client"}""", false)]
    [InlineData(200, "[]", false)]
    public async Task ABusyProviderIsTransientAndItsWaitIsKept(int status, string body, bool transient)
    {
        using var provider = new Provider(_ =>
        {
            var reply = Reply(body, status);
            reply.Headers.TryAddWithoutValidation("Retry-After", "60");
            return reply;
        });
        var error = await Assert.ThrowsAsync<OAuthFailure>(() => provider.Acquire(Credentials()));
        Assert.Equal(transient, error.Transient);
        if (transient) Assert.Equal(TimeSpan.FromSeconds(60), error.RetryAfter);
        CheckSanitized(error);
    }

    [Fact]
    public async Task ProviderAndTransportFailuresDoNotCarryPrivateExceptionDetails()
    {
        foreach (var failure in new Exception[]
        {
            new HttpRequestException(Private, new IOException(Endpoint)),
            new OperationCanceledException(Private)
        })
        {
            using var provider = new Provider(_ => throw failure);
            var error = await Assert.ThrowsAsync<OAuthFailure>(() => provider.Acquire(Credentials()));
            CheckSanitized(error);
            Assert.Single(provider.Calls);
        }
    }

    [Fact]
    public async Task RejectsMalformedDuplicateAndOversizedFieldsWithoutEchoingTheResponse()
    {
        foreach (string bad in new[]
        {
            Private, "[]", "{}", Success.Replace("bEaReR", "mac"), Success.Replace("access_token", "other"),
            Success.Replace("sample.a_b-4~+/==", " "), Success.Replace("sample.a_b-4~+/==", "x y"),
            Success.Replace("sample.a_b-4~+/==", "x\\r\\ny"), Success.Replace("sample.a_b-4~+/==", "xé"),
            Success.Replace("sample.a_b-4~+/==", ""), Success.Replace("sample.a_b-4~+/==", new string('a', 16_385)),
            Success.Replace("\"90\"", "0"), Success.Replace("\"90\"", "1.5"), Success.Replace("\"90\"", "31536001"),
            Success.Replace("\"90\"", "null"),
            Success[..^1] + ""","access_token":"synthetic-private-value"}""",
            Success[..^1] + ""","scope":"bad  scope"}""",
            Success[..^1] + ""","scope":" "}""", Success[..^1] + ""","scope":null}""", Success[..^1] + ""","scope":[]}""",
            Success[..^1] + ""","refresh_token":null}""",
            Success[..^1] + ""","refresh_token":"line\nbreak"}""",
            Success.PadRight(OAuthEndpoint.BodyLimit + 1)
        })
        {
            using var provider = new Provider(_ => Reply(bad));
            var error = await Assert.ThrowsAsync<OAuthFailure>(() => provider.Acquire(Credentials()));
            CheckSanitized(error);
            Assert.Single(provider.Calls);
        }
    }

    [Fact]
    public async Task ASlowResponseCannotExtendAnExpiredTokenOrDefeatTheRequestedRefreshSkew()
    {
        using var expired = new Provider(_ => Reply(Success)) { Latency = 90 };
        await Assert.ThrowsAsync<OAuthFailure>(() => expired.Acquire(Credentials()));

        using var provider = new Provider(_ => Reply(Success)) { Latency = 30 };
        var cache = new OAuthCache(() => provider.Now);
        var request = Credentials();
        Task<OAuthResult> Get() => cache.GetAsync(request.CacheKey(null), false, TimeSpan.FromSeconds(request.Skew),
            token => provider.Acquire(request, token), default);
        var first = await Get();
        Assert.Equal(TimeSpan.FromSeconds(60), first.ExpiresAt - provider.Now);
        Assert.NotSame(first, await Get());
        Assert.Equal(2, provider.Calls.Count);
    }

    [Theory]
    [InlineData(400, 400)]
    [InlineData(403, 429)] // Auth0 deviates from the RFC 8628 status codes.
    public async Task DevicePollingKeepsSlowDownAndTimeoutBackoffAndUsesTheLastPollForExpiry(int pending, int slowDown)
    {
        using var provider = new Provider(index => index switch
        {
            0 => Reply(Challenge),
            1 or 3 => Error("authorization_pending", pending),
            2 or 5 => Error("slow_down", slowDown),
            4 => throw new TaskCanceledException(Private),
            _ => Reply(Success)
        }) { Latency = 1 };
        var result = await provider.Acquire(Device());

        Assert.Equal(("https://login.example/check", "ABCD-1234", 300), Assert.Single(provider.Prompts));
        Assert.Equal(new[] { 5, 5, 10, 10, 20, 25 }, provider.Delays);
        Assert.Equal(7, provider.Calls.Count);
        var challenge = provider.Calls[0];
        Assert.Equal(DeviceUrl, challenge.Url);
        challenge.CheckForm(("client_id", "app"), ("scope", "read write"));
        Assert.All(provider.Calls, call => Assert.Null(call.Authorization));
        Assert.All(provider.Calls.Skip(1), call =>
        {
            Assert.Equal(Endpoint, call.Url);
            call.CheckForm(("client_id", "app"), ("device_code", "local+device/code"),
                ("grant_type", "urn:ietf:params:oauth:grant-type:device_code"));
        });
        Assert.Equal(provider.Now.AddSeconds(89), result.ExpiresAt);
        Assert.Equal("read write", result.Scopes);
    }

    [Theory]
    [InlineData("access_denied", 400, "access_denied")]
    [InlineData("access_denied", 403, "access_denied")]
    [InlineData("authorization_declined", 400, "access_denied")]
    [InlineData("expired_token", 403, "expired_token")]
    [InlineData("authorization_pending", 503, "rejected")]
    [InlineData(Private, 400, "rejected")]
    public async Task TerminalDeviceErrorsStopPollingAndDoNotLeakTheUserOrDeviceCode(string code, int status, string expected)
    {
        using var provider = new Provider(index => index == 0
            ? Reply(Challenge.Replace("900", """60,"interval":2""")) : Error(code, status)) { Latency = 1 };
        var error = await Assert.ThrowsAsync<OAuthFailure>(() => provider.Acquire(Device()));
        CheckSanitized(error);
        Assert.Contains(expected, error.Message);
        Assert.Equal(59, Assert.Single(provider.Prompts).Seconds);
        Assert.Equal(2, Assert.Single(provider.Delays));
        Assert.Equal(2, provider.Calls.Count);
    }

    [Fact]
    public async Task InvalidDeviceChallengesNeverReachThePromptOrTokenEndpoint()
    {
        foreach (var response in new[]
        {
            Challenge.Replace("https://", "http://"), Challenge.Replace("ABCD-1234", "bad\\nline"),
            Challenge.Replace("ABCD-1234", new string('A', 129)), Challenge.Replace("device_code", "missing"),
            Challenge.Replace("900", "0"), Challenge.Replace("900", """60,"interval":0""")
        })
        {
            using var provider = new Provider(_ => Reply(response));
            var error = await Assert.ThrowsAsync<OAuthFailure>(() => provider.Acquire(Device()));
            CheckSanitized(error);
            Assert.Empty(provider.Prompts);
            Assert.Empty(provider.Delays);
            Assert.Single(provider.Calls);
        }

        using var denied = new Provider(_ => Error("invalid_client", 401));
        var rejected = await Assert.ThrowsAsync<OAuthFailure>(() => denied.Acquire(Device()));
        Assert.Contains("invalid_client", rejected.Message);
        Assert.Empty(denied.Prompts);
        Assert.Single(denied.Calls);
    }

    [Fact]
    public async Task DecliningTheDevicePromptNeverSubmitsTheDeviceCode()
    {
        using var provider = new Provider(_ => Reply(Challenge))
        {
            OnPrompt = () => throw OAuthFailure.Provider("access_denied")
        };
        var error = await Assert.ThrowsAsync<OAuthFailure>(() => provider.Acquire(Device()));
        Assert.Contains("access_denied", error.Message);
        CheckSanitized(error);
        Assert.Single(provider.Prompts);
        Assert.Empty(provider.Delays);
        Assert.Single(provider.Calls);
    }

    [Fact]
    public async Task WakingAfterDeviceExpiryStopsBeforeTheFirstPoll()
    {
        using var provider = new Provider(_ => Reply(Challenge.Replace("900", "8"))) { LateBy = 3 };
        var error = await Assert.ThrowsAsync<OAuthFailure>(() => provider.Acquire(Device()));
        Assert.Contains("expired_token", error.Message);
        Assert.Equal(5, Assert.Single(provider.Delays));
        Assert.Single(provider.Calls);
    }

    [Theory]
    [InlineData(10, 0, 0, 0)]
    [InlineData(0, 10, 1, 0)]
    [InlineData(0, 0, 1, 1)]
    public async Task DeviceExpirationIncludesChallengeLatencyPromptAndPolling(
        int latency, int promptTime, int prompts, int polls)
    {
        using var provider = new Provider(index => index == 0
            ? Reply(Challenge.Replace("900", "10")) : Error("authorization_pending"))
        {
            Latency = latency,
            PromptTime = promptTime
        };
        var error = await Assert.ThrowsAsync<OAuthFailure>(() => provider.Acquire(Device()));
        Assert.Contains("expired_token", error.Message);
        Assert.Equal(prompts, provider.Prompts.Count);
        Assert.Equal(polls, provider.Delays.Count);
        Assert.Equal(polls + 1, provider.Calls.Count);
    }

    [Theory]
    [InlineData(6, 0)]
    [InlineData(2, 3)]
    public async Task AttendedSignInCountsTowardTheFirstPollInterval(int promptTime, int delay)
    {
        using var provider = new Provider(index => index == 0
            ? Reply(Challenge.Replace("900", "10").Replace("/check", "/check?client_id=browser"))
            : Reply(Success)) { PromptTime = promptTime };
        var result = await provider.Acquire(Device());
        Assert.Equal("sample.a_b-4~+/==", result.AccessToken);
        Assert.Equal(Start.AddSeconds(promptTime + delay), provider.Now);
        Assert.Equal(delay == 0 ? 0 : 1, provider.Delays.Count);
        Assert.Equal(2, provider.Calls.Count);
    }

    [Fact]
    public async Task ALongPromptDoesNotShortenSubsequentPollingIntervals()
    {
        using var provider = new Provider(index => index switch
        {
            0 => Reply(Challenge),
            1 => Error("authorization_pending"),
            2 => Error("slow_down"),
            _ => Reply(Success)
        }) { PromptTime = 31 };
        await provider.Acquire(Device());
        Assert.Equal(new[] { 5, 10 }, provider.Delays);
    }

    [Theory]
    [InlineData("before", 0)]
    [InlineData("prompt", 1)]
    [InlineData("delay", 1)]
    [InlineData("poll", 2)]
    public async Task CallerCancellationIsNeverTreatedAsARetryableTimeout(string when, int expectedRequests)
    {
        using var source = new CancellationTokenSource();
        if (when == "before") source.Cancel();
        using var provider = new Provider(index =>
        {
            if (index == 0) return Reply(Challenge);
            source.Cancel();
            throw new TaskCanceledException(Private);
        })
        {
            OnPrompt = when == "prompt" ? source.Cancel : null,
            OnDelay = when == "delay" ? source.Cancel : null
        };
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.Acquire(Device(), source.Token));
        Assert.Equal(source.Token, error.CancellationToken);
        CheckSanitized(error);
        Assert.Equal(expectedRequests, provider.Calls.Count);
    }

    [Fact]
    public void KeysPartitionApplicationsCredentialsTransportCertificatesAndAttendedWorkflows()
    {
        var baseline = Credentials();
        using var first = Certificate();
        using var second = Certificate();
        var primary = baseline.CacheKey(null);
        Assert.True(OAuthCache.ValidKey(primary));
        Assert.Equal(primary, Credentials().CacheKey(null));
        Assert.Distinct(new[]
        {
            primary, Credentials(client: "other").CacheKey(null), Credentials(secret: "rotated").CacheKey(null),
            Credentials(scopes: "read").CacheKey(null), Credentials(endpoint: Endpoint + "x").CacheKey(null),
            Credentials(profile: """{"proxyMode":"none"}""").CacheKey(null),
            Credentials(authentication: OAuthClientAuthentication.ClientSecretPost).CacheKey(null),
            CertificateKey(first), CertificateKey(second), Device().CacheKey(null),
            Device(workflow: Guid.Parse("73c680b2-abed-4899-8c37-46a2de15a1cf")).CacheKey(null),
            GrantKey(OAuthGrant.RefreshToken, "old"), GrantKey(OAuthGrant.RefreshToken, "new"),
            GrantKey(OAuthGrant.JwtBearer, "old"), GrantKey(OAuthGrant.JwtBearer, "new"),
            SigningKey(), SigningKey(OAuthSigningAlgorithm.RS256), SigningKey(keyId: "other"), SigningKey(audience: "other")
        });

        string CertificateKey(X509Certificate2 certificate) => new OAuthRequest
        {
            Endpoint = baseline.Endpoint, Client = baseline.Client, Profile = baseline.Profile,
            Authentication = OAuthClientAuthentication.None, MutualTls = true, Thumbprint = certificate.Thumbprint
        }.CacheKey(certificate);

        string SigningKey(OAuthSigningAlgorithm algorithm = default, string? keyId = null, string? audience = null) => new OAuthRequest
        {
            Endpoint = baseline.Endpoint, Client = baseline.Client, Profile = baseline.Profile,
            Authentication = OAuthClientAuthentication.PrivateKeyJwt, Thumbprint = first.Thumbprint,
            SigningAlgorithm = algorithm, KeyId = keyId, Audience = audience
        }.CacheKey(first);

        string GrantKey(OAuthGrant grant, string value) => new OAuthRequest
        {
            Endpoint = baseline.Endpoint, Client = baseline.Client, Profile = baseline.Profile,
            Authentication = OAuthClientAuthentication.None, Grant = grant,
            Assertion = grant == OAuthGrant.JwtBearer ? value : null,
            Refresh = grant == OAuthGrant.RefreshToken ? value : null
        }.CacheKey(null);
    }

    [Fact]
    public void InvalidGrantSettingsFailBeforeCredentialOrCertificateUse()
    {
        foreach (var url in new[] { "http://issuer.example/token", "https://issuer.example/token#fragment",
            "https://user:synthetic-private-value@issuer.example/token", "https://issuer.example/white space" })
            CheckSanitized(Assert.Throws<OAuthFailure>(() => OAuthEndpoint.Https(url)));

        var endpoint = new Uri(Endpoint);
        foreach (var request in new[]
        {
            Credentials(client: ""), Credentials(secret: ""), Credentials(secret: "invalid\nvalue"),
            Credentials(scopes: "read  write"), Credentials(scopes: "read\\write"), Credentials(scopes: "read\"write"),
            Credentials(skew: -1), Credentials(skew: 3601),
            Credentials(authentication: OAuthClientAuthentication.None),
            Credentials(authentication: OAuthClientAuthentication.PrivateKeyJwt),
            new OAuthRequest { Client = "app", Secret = Private },
            new OAuthRequest { Endpoint = endpoint, Client = "app", Authentication = OAuthClientAuthentication.None },
            new OAuthRequest { Endpoint = endpoint, Client = "app", Secret = Private, Grant = OAuthGrant.RefreshToken },
            new OAuthRequest { Endpoint = endpoint, Client = "app", Secret = Private, Grant = OAuthGrant.JwtBearer },
            new OAuthRequest { Endpoint = endpoint, Client = "app", Secret = Private, Refresh = Private },
            new OAuthRequest { Endpoint = endpoint, Client = "app", Secret = Private, Assertion = Private },
            new OAuthRequest { Endpoint = endpoint, Client = "app", Secret = Private, KeyId = "unexpected" },
            new OAuthRequest { Endpoint = endpoint, Client = "app", Secret = Private, SigningAlgorithm = OAuthSigningAlgorithm.RS256 },
            Signing((OAuthSigningAlgorithm)2),
            new OAuthRequest { Endpoint = endpoint, Client = "app", Secret = Private, MutualTls = true },
            Device(url: "https://other.example/device"), Device(url: "https://issuer.example:8443/device"),
            Device(workflow: Guid.Empty), Device(disk: true)
        })
            CheckSanitized(Assert.Throws<OAuthFailure>(request.Validate));

        new OAuthRequest { Endpoint = endpoint, Client = "app", Secret = Private }.Validate();
        Signing(OAuthSigningAlgorithm.RS256).Validate();
        Credentials(skew: 0).Validate();
        Credentials(skew: 3600).Validate();

        OAuthRequest Signing(OAuthSigningAlgorithm algorithm) => new()
        {
            Endpoint = endpoint, Client = "app", Authentication = OAuthClientAuthentication.PrivateKeyJwt,
            Thumbprint = new string('1', 40), SigningAlgorithm = algorithm
        };
    }

    [Theory]
    [InlineData("%67rant_type")]
    [InlineData("client_%73ecret")]
    [InlineData("CLIENT_ID")]
    [InlineData("scope")]
    [InlineData("assertion")]
    [InlineData("client_assertion")]
    [InlineData("client_assertion_type")]
    [InlineData("refresh_token")]
    [InlineData("access_token")]
    [InlineData("device_code")]
    [InlineData("password")]
    public async Task IdentityEndpointsRejectOAuthParametersInTheQuery(string name)
    {
        using var provider = new Provider(_ => Reply(Success));
        var suffix = $"&{name}={Private}";
        foreach (var request in new[] { Credentials(endpoint: Endpoint + suffix), Device(url: DeviceUrl + "?v=1" + suffix) })
            CheckSanitized(await Assert.ThrowsAsync<OAuthFailure>(() => provider.Acquire(request)));
        Assert.Empty(provider.Calls);
    }

    private static OAuthRequest Credentials(string client = "app", string secret = Private, string scopes = "read write",
        int skew = 60, string endpoint = Endpoint, string profile = "{}",
        OAuthClientAuthentication authentication = OAuthClientAuthentication.Basic) => new()
    {
        Endpoint = OAuthEndpoint.Https(endpoint), Client = client, Secret = secret, Scopes = scopes, Skew = skew,
        Authentication = authentication, Profile = Profile(profile)
    };

    private static OAuthRequest Device(string url = DeviceUrl, Guid? workflow = null, bool disk = false) => new()
    {
        Endpoint = new(Endpoint), Client = "app", DeviceUrl = url, Scopes = "read write", Disk = disk,
        Grant = OAuthGrant.DeviceCode, Authentication = OAuthClientAuthentication.None,
        AttendedWorkflow = workflow ?? WorkflowId, Profile = Profile("{}")
    };

    private static HttpProfile Profile(string json) => OutboundHttp.Resolve(new RunConfiguration(
        inputs: new() { [HttpProfile.SettingsKey] = json }, environment: _ => null,
        machine: () => new Dictionary<string, string>())).Profile;

    private static X509Certificate2 Certificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=synthetic-client", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(Start.AddHours(-1), Start.AddHours(1));
    }

    private static HttpResponseMessage Reply(string body, int status = 200) =>
        new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(string code, int status = 400) =>
        Reply(JsonSerializer.Serialize(new { error = code, error_description = Private, error_uri = Endpoint }), status);

    private static void CheckSanitized(Exception error)
    {
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(Private, error.ToString());
        Assert.DoesNotContain(Endpoint, error.ToString());
        Assert.DoesNotContain("ABCD-1234", error.ToString());
        Assert.DoesNotContain("local+device/code", error.ToString());
    }

    private sealed record Call(string Url, string? Authorization, string Form)
    {
        internal Dictionary<string, string> Fields() => Form.Split('&').Select(field => field.Split('=', 2))
            .ToDictionary(pair => WebUtility.UrlDecode(pair[0]), pair => WebUtility.UrlDecode(pair[1]));

        internal void CheckForm(params (string Name, string Value)[] expected)
        {
            var fields = Fields();
            Assert.Equal(expected.Length, fields.Count);
            foreach (var (name, value) in expected) Assert.Equal(value, fields[name]);
        }
    }

    // Only the protocol under test owns this client. No sockets, wall-clock delays or Windows UI.
    private sealed class Provider(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal DateTimeOffset Now { get; private set; } = Start;
        internal int Latency { get; init; }
        internal int PromptTime { get; init; }
        internal int LateBy { get; init; }
        internal Action? OnDelay { get; init; }
        internal Action? OnPrompt { get; init; }
        internal List<Call> Calls { get; } = [];
        internal List<(string Url, string Code, int Seconds)> Prompts { get; } = [];
        internal List<int> Delays { get; } = [];

        internal async Task<OAuthResult> Acquire(OAuthRequest request, CancellationToken token = default,
            X509Certificate2? certificate = null)
        {
            request.Validate();
            using var client = new HttpClient(this, disposeHandler: false)
            {
                MaxResponseContentBufferSize = OAuthEndpoint.BodyLimit
            };
            var protocol = new OAuthProtocol(client)
            {
                UtcNow = () => Now,
                Prompt = (url, code, remaining) =>
                {
                    Prompts.Add((url.OriginalString, code, remaining));
                    Now = Now.AddSeconds(PromptTime);
                    OnPrompt?.Invoke();
                },
                Delay = (duration, cancellation) =>
                {
                    Delays.Add(checked((int)duration.TotalSeconds));
                    Now += duration + TimeSpan.FromSeconds(LateBy);
                    OnDelay?.Invoke();
                    cancellation.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }
            };
            return await protocol.AcquireAsync(request, certificate, token);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("application/json", Assert.Single(request.Headers.Accept).MediaType);
            Assert.Equal("application/x-www-form-urlencoded", request.Content?.Headers.ContentType?.MediaType);
            Calls.Add(new Call(request.RequestUri!.OriginalString, request.Headers.Authorization?.ToString(),
                await request.Content!.ReadAsStringAsync(token)));
            Now = Now.AddSeconds(Latency);
            return respond(Calls.Count - 1);
        }
    }
}
