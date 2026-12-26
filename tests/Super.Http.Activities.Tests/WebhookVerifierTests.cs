using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Super.Http.Activities.Tests;

public sealed class WebhookVerifierTests
{
    private sealed record Sample(WebhookPreset Preset, string Secret, string Body, long Time, params (string Name, string Value)[] Headers)
    {
        internal Dictionary<string, string> Map => Headers.ToDictionary(header => header.Name, header => header.Value);
    }

    // GitHub, Slack and Standard Webhooks publish these examples: docs.github.com (validating webhook deliveries),
    // docs.slack.dev (verifying requests from Slack) and tests/test_webhooks.py of the Python library in
    // github.com/standard-webhooks/standard-webhooks.
    // Stripe and Shopify publish the format only. Python's hmac module made these two signatures.
    private static readonly Sample[] Samples =
    [
        new(WebhookPreset.GitHub, "It's a Secret to Everybody", "Hello, World!", 0,
            ("X-Hub-Signature-256", "sha256=757107ea0eb2509fc211221cce984b8a37570b6d7586c22c46f4379c8b043e17")),
        new(WebhookPreset.Slack, "8f742231b10e8888abcd99yyyzzz85a5",
            "token=xyzz0WbapA4vBCDEFasx0q6G&team_id=T1DC2JH3J&team_domain=testteamnow&channel_id=G8PSS9T3V&channel_name=foobar&" +
            "user_id=U2CERLKJA&user_name=roadrunner&command=%2Fwebhook-collect&text=&response_url=https%3A%2F%2Fhooks.slack.com%2F" +
            "commands%2FT1DC2JH3J%2F397700885554%2F96rGlfmibIGlgcZRskXaIFfN&trigger_id=398738663015.47445629121.803a0bc887a14d10d2c447fce8b6703c",
            1531420618, ("X-Slack-Request-Timestamp", "1531420618"),
            ("X-Slack-Signature", "v0=a2114d57b48eac39b9ad189dd8316235a7b4a8d21a10bd27519666489c69b503")),
        new(WebhookPreset.StandardWebhooks, "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw", "{\"test\": 2432232314}", 1614265330,
            ("webhook-id", "msg_p5jXN8AQM9LWM0D4loKWxJek"), ("webhook-timestamp", "1614265330"),
            ("webhook-signature", "v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=")),
        new(WebhookPreset.Stripe, "whsec_test_secret", "{\"id\":\"evt_1\",\"object\":\"event\"}", 1700000000,
            ("Stripe-Signature", "t=1700000000,v1=0c8670ed117751cc551a20e35839447075c42800ea3cf3e8a2fbda99cd1e6edd,v0=00,payload=a25aefc6")),
        new(WebhookPreset.Shopify, "shpss_fixture", "{\"id\":820982911946154508}", 0,
            ("X-Shopify-Hmac-SHA256", "QUjAd6PaQHVOOvd4oLFtEByCuxFq0tBTxlmfNVHH4fI="))
    ];

    public static TheoryData<WebhookPreset> Presets => [.. Samples.Select(sample => sample.Preset)];

    private static Sample Of(WebhookPreset preset) => Samples.Single(sample => sample.Preset == preset);

    private static string? Check(WebhookVerifier verifier, IReadOnlyDictionary<string, string>? headers, byte[] body, string[] secrets, double now,
        int tolerance = 300)
    {
        try
        {
            verifier.Check(headers, body, [.. secrets.Select(verifier.Secret)], tolerance, DateTimeOffset.UnixEpoch.AddSeconds(now));
            return null;
        }
        catch (SignatureRejectedException ex) { return ex.Message; }
    }

    private static string? Check(Sample sample, Dictionary<string, string>? headers = null, byte[]? body = null, string? secret = null, double late = 0) =>
        Check(WebhookVerifier.For(sample.Preset), headers ?? sample.Map, body ?? Encoding.UTF8.GetBytes(sample.Body),
            [secret ?? sample.Secret], sample.Time + late);

    [Theory]
    [MemberData(nameof(Presets))]
    public void AcceptsTheKnownRequestAndNoChange(WebhookPreset preset)
    {
        var sample = Of(preset);
        Assert.Null(Check(sample));
        byte[] body = Encoding.UTF8.GetBytes(sample.Body);
        body[^1] ^= 1;
        const string mismatch = "The signature does not match the body and the secret.";
        Assert.Equal(mismatch, Check(sample, body: body));
        Assert.Equal(mismatch, Check(sample, body: [.. Encoding.UTF8.GetBytes(sample.Body), (byte)'\n']));
        // Still Base64 for the sender that needs it.
        Assert.Equal(mismatch, Check(sample, secret: sample.Secret[..^4] + "AAAA"));
        // Neither the name of a header nor space around its value matters.
        Assert.Null(Check(sample, sample.Map.ToDictionary(header => header.Key.ToUpperInvariant(), header => " " + header.Value + " ")));
        foreach (string name in sample.Map.Keys)
        {
            var headers = sample.Map;
            headers.Remove(name);
            Assert.Equal($"The header {name} is missing.", Check(sample, headers));
        }
        Assert.EndsWith(" is missing.", Check(WebhookVerifier.For(preset), null, body, [sample.Secret], 0));
    }

    [Theory]
    [InlineData(WebhookPreset.Slack)]
    [InlineData(WebhookPreset.StandardWebhooks)]
    [InlineData(WebhookPreset.Stripe)]
    public void TheReplayWindowHasTwoEnds(WebhookPreset preset)
    {
        Assert.Null(Check(Of(preset), late: 300));
        Assert.Null(Check(Of(preset), late: -300));
        Assert.Equal("The timestamp is outside the replay window.", Check(Of(preset), late: 301));
        Assert.Equal("The timestamp is outside the replay window.", Check(Of(preset), late: -301));
    }

    [Fact]
    public void ANewTimestampNeedsANewSignature()
    {
        var slack = Of(WebhookPreset.Slack);
        var headers = slack.Map;
        headers["X-Slack-Request-Timestamp"] = "1531420619";
        Assert.Equal("The signature does not match the body and the secret.", Check(slack, headers));
        foreach (string time in new[] { "-1531420618", "+1531420618", "1531420618.0", "0x5b47", "15314206181234", "now", "１５３１４２０６１８", "1531420618\0" })
        {
            headers["X-Slack-Request-Timestamp"] = time;
            Assert.Equal("The timestamp is not a Unix time.", Check(slack, headers));
        }
        var stripe = Of(WebhookPreset.Stripe);
        foreach (string value in new[] { "v1=00", "t=1700000000,t=1700000000,v1=00" })
            Assert.Equal("The signature header has no single timestamp.", Check(stripe, new() { ["Stripe-Signature"] = value }));
    }

    [Fact]
    public void OneOfSeveralSignaturesAndSecretsIsEnough()
    {
        var standard = Of(WebhookPreset.StandardWebhooks);
        var headers = standard.Map;
        headers["webhook-signature"] = "v1a,AAAA v2a,AAAA v1,AAAA v1,not-base64 " + headers["webhook-signature"];
        Assert.Null(Check(standard, headers));
        // The prefix of the secret is optional.
        Assert.Null(Check(standard, secret: standard.Secret["whsec_".Length..]));
        var github = Of(WebhookPreset.GitHub);
        var verifier = WebhookVerifier.For(WebhookPreset.GitHub);
        Assert.Null(Check(verifier, github.Map, Encoding.UTF8.GetBytes(github.Body), ["new", github.Secret], 0));
        Assert.NotNull(Check(verifier, github.Map, Encoding.UTF8.GetBytes(github.Body), ["new", "newer"], 0));
    }

    [Theory]
    [InlineData("")]
    [InlineData("sha256=")]
    [InlineData("757107ea0eb2509fc211221cce984b8a37570b6d7586c22c46f4379c8b043e17")]
    [InlineData("sha1=757107ea0eb2509fc211221cce984b8a37570b6d7586c22c46f4379c8b043e17")]
    [InlineData("sha256=757107ea0eb2509fc211221cce984b8a37570b6d7586c22c46f4379c8b043e")]
    [InlineData("sha256=757107ea0eb2509fc211221cce984b8a37570b6d7586c22c46f4379c8b043e17,sha256=00")]
    public void RefusesAnIncompleteSignature(string value) =>
        Assert.NotNull(Check(Of(WebhookPreset.GitHub), new() { ["X-Hub-Signature-256"] = value }));

    [Fact]
    public void RefusesTwoHeadersOfOneNameAndAnIdThatMovesABorder()
    {
        var github = Of(WebhookPreset.GitHub);
        var twice = github.Map;
        twice.Add("x-hub-signature-256", "sha256=00");
        Assert.Equal("The header X-Hub-Signature-256 is there more than once.", Check(github, twice));

        // The signed text msg.1614265330.5.x can also be read as the ID msg.1614265330 with the time 5.
        var standard = Of(WebhookPreset.StandardWebhooks);
        var headers = standard.Map;
        headers["webhook-id"] = "msg.1614265330";
        Assert.Equal("The message ID contains a full stop.", Check(standard, headers));
    }

    [Fact]
    public void ReadsACustomFormat()
    {
        // Python's hmac module made this signature of POST/hook{"a":1}1700000000123.
        var verifier = WebhookVerifier.Custom("X-Mac", "sig ", WebhookSignatureEncoding.Base64, WebhookHash.Sha512, "X-Time",
            "POST/hook{body}{timestamp}", SecretEncoding.Hex);
        var headers = new Dictionary<string, string>
        {
            ["x-time"] = "1700000000123",
            ["x-mac"] = "sig Fi7vs1DVExET9Hs4b+OzcDnsg5OTMaN5e6GxeY87e4mZV3fLBUTr+kKAcW+24JhAL6EP1TdowdfwtfFiu0SdmQ=="
        };
        string[] secret = ["000102030405060708090a0b0c0d0e0f"];
        byte[] body = "{\"a\":1}"u8.ToArray();
        Assert.Null(Check(verifier, headers, body, secret, 1700000010));
        Assert.Equal("The timestamp is outside the replay window.", Check(verifier, headers, body, secret, 1700000010, tolerance: 5));
        // A mark in the body is not replaced.
        Assert.Equal("The signature does not match the body and the secret.", Check(verifier, headers, "{timestamp}"u8.ToArray(), secret, 1700000010));
    }

    private const string TestSecret = "synthetic";
    private const string NoSeparator = "The signed content has no separator between the timestamp and the body, so the timestamp must be in milliseconds.";

    private static string? Check(string template, string time, string body, long now, string signed)
    {
        byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(TestSecret), Encoding.UTF8.GetBytes(signed));
        return Check(WebhookVerifier.Custom("X-Mac", null, default, default, "X-Time", template, default),
            new Dictionary<string, string> { ["X-Mac"] = Convert.ToHexString(mac), ["X-Time"] = time }, Encoding.UTF8.GetBytes(body), [TestSecret], now);
    }

    // Each pair of a time and a body gives the same signed text and is inside the replay window at its own time.
    [Theory]
    [InlineData("{timestamp}{body}", "1700000000123hello", "1700000000", "123hello", 1700000010, "1700000000123", "hello", 1700000010)]
    [InlineData("v1:{timestamp}0{body}", "v1:17000000000120hello", "1700000000", "120hello", 1700000010, "1700000000012", "hello", 1700000010)]
    [InlineData("{body}{timestamp}", "n=1701700000000", "1700000000", "n=170", 1700000010, "1701700000000", "n=", 1701700010)]
    public void DigitsCannotMoveBetweenTheTimestampAndTheBody(string template, string signed, string shortTime, string body, long now,
        string longTime, string otherBody, long later)
    {
        Assert.Equal(NoSeparator, Check(template, shortTime, body, now, signed));
        Assert.Null(Check(template, longTime, otherBody, later, signed));
        // Seconds with three zeros before them have 13 digits too.
        string zeros = "000" + shortTime;
        Assert.Equal(NoSeparator, Check(template, zeros, "", now, template.Replace("{timestamp}", zeros).Replace("{body}", "")));
    }

    [Theory]
    [InlineData("{timestamp}.{body}")]
    [InlineData("{body}\n0{timestamp}")]
    [InlineData("{timestamp}/1{body}")]
    public void ASeparatorLeavesTheUnitToTheSender(string template)
    {
        foreach (string time in new[] { "1700000000", "1700000000123" })
            Assert.Null(Check(template, time, "123", 1700000010, template.Replace("{timestamp}", time).Replace("{body}", "123")));
    }

    [Theory]
    [InlineData("", null, null)]
    [InlineData("X-Mac", null, "{timestamp}.{body}")]
    [InlineData("X-Mac", "X-Time", null)]
    [InlineData("X-Mac", "X-Time", "{body}")]
    [InlineData("X-Mac", null, "v1")]
    [InlineData("X-Mac", null, "{body}{body}")]
    public void RefusesACustomFormatWithAGap(string header, string? time, string? content) =>
        Assert.Throws<SignatureSettingsException>(() => WebhookVerifier.Custom(header, null, default, default, time, content, default));

    [Theory]
    [InlineData(WebhookPreset.GitHub, "")]
    [InlineData(WebhookPreset.GitHub, null)]
    [InlineData(WebhookPreset.StandardWebhooks, "whsec_")]
    [InlineData(WebhookPreset.StandardWebhooks, "whsec_not base64")]
    [InlineData(WebhookPreset.StandardWebhooks, "whpk_uWKK13PfwqyOgrqT0OrWKcS2uVD7e89+oUKnkoPjx7w=")]
    public void RefusesASecretThatIsNone(WebhookPreset preset, string? secret)
    {
        var error = Assert.Throws<SignatureSettingsException>(() => WebhookVerifier.For(preset).Secret(secret));
        Assert.Equal("The shared secret is empty or does not match its encoding.", error.Message);
    }

    [Fact]
    public void APublicKeyIsNoWebhookSecret()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string der = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        foreach (var preset in new[] { WebhookPreset.GitHub, WebhookPreset.StandardWebhooks })
            foreach (string text in new[] { der, Convert.ToBase64String(Encoding.UTF8.GetBytes(key.ExportSubjectPublicKeyInfoPem())) })
                Assert.Contains("key document", Assert.Throws<SignatureSettingsException>(() => WebhookVerifier.For(preset).Secret(text)).Message);
    }

    [Fact]
    public void AnUnknownSenderIsAnError()
    {
        Assert.Throws<SignatureSettingsException>(() => WebhookVerifier.For(WebhookPreset.Custom));
        Assert.Throws<SignatureSettingsException>(() => WebhookVerifier.For((WebhookPreset)99));
        Assert.Throws<SignatureSettingsException>(() => WebhookVerifier.Custom("X", null, (WebhookSignatureEncoding)9, default, null, null, default));
        Assert.Throws<SignatureSettingsException>(() => WebhookVerifier.Custom("X", null, default, (WebhookHash)9, null, null, default));
    }
}
