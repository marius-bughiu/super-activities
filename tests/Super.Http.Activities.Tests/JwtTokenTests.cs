using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Xunit;
using static Super.Http.Activities.JwtAlgorithm;

namespace Super.Http.Activities.Tests;

public sealed class JwtTokenTests
{
    private const string Issuer = "https://issuer.example.org", Audience = "orders";
    private const string Secret = "a shared secret with more than 64 bytes, only for the tests of this file";
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    // RFC 7515, appendix A.1 to A.3.
    private const string RfcClaims = "eyJpc3MiOiJqb2UiLA0KICJleHAiOjEzMDA4MTkzODAsDQogImh0dHA6Ly9leGFtcGxlLmNvbS9pc19yb290Ijp0cnVlfQ";
    private const string RfcSecret = "AyM1SysPpbyDfgZld3umj1qzKObwVMkoqQ-EstJQLr_T-1qS0gZH75aKtMN3Yj0iPS4hcgUuTwjAzZr1Z9CAow";
    private const string RfcHs256 = "eyJ0eXAiOiJKV1QiLA0KICJhbGciOiJIUzI1NiJ9." + RfcClaims + ".dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
    private const string RfcRsaKey = """
        {"kty":"RSA","e":"AQAB","n":"ofgWCuLjybRlzo0tZWJjNiuSfb4p4fAkd_wWJcyQoTbji9k0l8W26mPddxHmfHQp-Vaw-4qPCJrcS2mJPMEzP1Pt0Bm4d4QlL-yRT-SFd2lZS-pCgNMsD1W_YpRPEwOWvG6b32690r2jZ47soMZo9wGzjb_7OMg0LOL-bSf63kpaSHSXndS5z5rexMdbBYUsLA9e-KXBdQOS-UTo7WTBEMa2R2CapHg665xsmtdVMTBQY4uDZlxvb3qCo5ZwKh9kG4LT6_I5IhlJH7aGhyxXFvUK-DWNmoudF8NAco9_h9iaGNj8q2ethFkMLs91kzk2PAcDTW9gb54h4FRWyuXpoQ"}
        """;
    private const string RfcRs256 = "eyJhbGciOiJSUzI1NiJ9." + RfcClaims + ".cC4hiUPoj9Eetdgtv3hF80EGrhuB__dzERat0XF9g2VtQgr9PJbu3XOiZj5RZmh7AAuHIm4Bh-0Qc_lF5YKt_O8W2Fp5jujGbds9uJdbF9CUAr7t1dnZcAcQjbKBYNX4BAynRFdiuB--f_nZLgrnbyTyWzO75vRK5h6xBArLIARNPvkSjtQBMHlb1L07Qe7K0GarZRmB_eSN9383LcOLn6_dO--xi12jzDwusC-eOkHWEsqtFZESc6BfI7noOPqvhJ1phCnvWh6IeYI2w9QOYEUipUTI8np6LbgGY9Fs98rqVt5AXLIhWkWywlVmtVrBp0igcN_IoypGlUPQGe77Rw";
    private const string RfcEcKey = """{"kty":"EC","crv":"P-256","x":"f83OJ3D2xF1Bg8vub9tLe1gHMzV76e8Tus9uPHvRVEU","y":"x_FEzRu9m36HLN_tue659LNpXW6pCyStikYjKIWI5a0"}""";
    private const string RfcEs256 = "eyJhbGciOiJFUzI1NiJ9." + RfcClaims + ".DtEhU3ljbEg8L38VWAfUAqOyKAM6-Xx-F4GawxaepmXFCgfTjDxw5djxLa8ISlSApmWQxfKTUJqPP3-Kg6NU1Q";

    // RFC 7520, sections 3 and 4. The payload is a sentence, not a set of claims.
    private const string BookText = "SXTigJlzIGEgZGFuZ2Vyb3VzIGJ1c2luZXNzLCBGcm9kbywgZ29pbmcgb3V0IHlvdXIgZG9vci4gWW91IHN0ZXAgb250byB0aGUgcm9hZCwgYW5kIGlmIHlvdSBkb24ndCBrZWVwIHlvdXIgZmVldCwgdGhlcmXigJlzIG5vIGtub3dpbmcgd2hlcmUgeW91IG1pZ2h0IGJlIHN3ZXB0IG9mZiB0by4";
    private const string BookKeys = """
        {"keys":[
        {"kty":"EC","kid":"bilbo.baggins@hobbiton.example","use":"sig","crv":"P-521","x":"AHKZLLOsCOzz5cY97ewNUajB957y-C-U88c3v13nmGZx6sYl_oJXu9A5RkTKqjqvjyekWF-7ytDyRXYgCF5cj0Kt","y":"AdymlHvOiLxXkEhayXQnNCvDX4h9htZaCJN34kfmC6pV5OhQHiraVySsUdaQkAgDPrwQrJmbnX9cwlGfP-HqHZR1"},
        {"kty":"RSA","kid":"bilbo.baggins@hobbiton.example","use":"sig","n":"n4EPtAOCc9AlkeQHPzHStgAbgs7bTZLwUBZdR8_KuKPEHLd4rHVTeT-O-XV2jRojdNhxJWTDvNd7nqQ0VEiZQHz_AJmSCpMaJMRBSFKrKb2wqVwGU_NsYOYL-QtiWN2lbzcEe6XC0dApr5ydQLrHqkHHig3RBordaZ6Aj-oBHqFEHYpPe7Tpe-OfVfHd1E6cS6M1FZcD1NNLYD5lFHpPI9bTwJlsde3uhGqC0ZCuEHg8lhzwOHrtIQbS0FVbb9k3-tVTU4fg_3L_vniUFAKwuCLqKnS2BYwdq_mzSnbLY7h_qixoR7jig3__kRhuaxwUkRz5iaiQkqgc5gHdrNP5zw","e":"AQAB"}]}
        """;

    private static JwtKeySet Keys(string json) => JwtKeySet.Parse(Encoding.UTF8.GetBytes(json))!;

    private static bool Verify(JwtKeySet keys, JwtToken token) => keys.Verify(token);

    [Theory]
    [InlineData(RfcRs256, RfcRsaKey, RS256)]
    [InlineData(RfcEs256, RfcEcKey, ES256)]
    public void VerifiesTheExamplesOfTheStandard(string text, string key, JwtAlgorithm algorithm)
    {
        var token = JwtToken.Read(text, [algorithm]);
        Assert.True(Verify(Keys(key), token));
        // The example has the right issuer and no audience.
        Assert.Equal("The token is for another audience.", Refusal(() =>
            token.CheckClaims(Rules("joe", "none", algorithm), DateTimeOffset.FromUnixTimeSeconds(1300819379))));
        token.Data[^1] ^= 1;
        Assert.False(Verify(Keys(key), token));
        // The right key for another algorithm of the same family is not enough.
        token.Data[^1] ^= 1;
        Assert.False(Keys(key).Verify(algorithm == RS256 ? PS256 : ES384, null, token.Data, token.Signature));
    }

    [Fact]
    public void ComputesTheSharedSecretExampleOfTheStandard()
    {
        var token = JwtToken.Read(RfcHs256, [HS256]);
        byte[] secret = JwtAlgorithms.Secret(HS256, RfcSecret, SecretEncoding.Base64Url);
        Assert.Equal(token.Signature, JwtAlgorithms.Hmac(HashAlgorithmName.SHA256, secret, token.Data));
    }

    [Theory]
    [InlineData(RS256, "eyJhbGciOiJSUzI1NiIsImtpZCI6ImJpbGJvLmJhZ2dpbnNAaG9iYml0b24uZXhhbXBsZSJ9", "MRjdkly7_-oTPTS3AXP41iQIGKa80A0ZmTuV5MEaHoxnW2e5CZ5NlKtainoFmKZopdHM1O2U4mwzJdQx996ivp83xuglII7PNDi84wnB-BDkoBwA78185hX-Es4JIwmDLJK3lfWRa-XtL0RnltuYv746iYTh_qHRD68BNt1uSNCrUCTJDt5aAE6x8wW1Kt9eRo4QPocSadnHXFxnt8Is9UzpERV0ePPQdLuW3IS_de3xyIrDaLGdjluPxUAhb6L2aXic1U12podGU0KLUQSE_oI-ZnmKJ3F4uOZDnd6QZWJushZ41Axf_fcIe8u9ipH84ogoree7vjbU5y18kDquDg")]
    [InlineData(PS384, "eyJhbGciOiJQUzM4NCIsImtpZCI6ImJpbGJvLmJhZ2dpbnNAaG9iYml0b24uZXhhbXBsZSJ9", "cu22eBqkYDKgIlTpzDXGvaFfz6WGoz7fUDcfT0kkOy42miAh2qyBzk1xEsnk2IpN6-tPid6VrklHkqsGqDqHCdP6O8TTB5dDDItllVo6_1OLPpcbUrhiUSMxbbXUvdvWXzg-UD8biiReQFlfz28zGWVsdiNAUf8ZnyPEgVFn442ZdNqiVJRmBqrYRXe8P_ijQ7p8Vdz0TTrxUeT3lm8d9shnr2lfJT8ImUjvAA2Xez2Mlp8cBE5awDzT0qI0n6uiP1aCN_2_jLAeQTlqRHtfa64QQSUmFAAjVKPbByi7xho0uTOcbH510a6GYmJUAfmWjwZ6oD4ifKo8DYM-X72Eaw")]
    [InlineData(ES512, "eyJhbGciOiJFUzUxMiIsImtpZCI6ImJpbGJvLmJhZ2dpbnNAaG9iYml0b24uZXhhbXBsZSJ9", "AE_R_YZCChjn4791jSQCrdPZCNYqHXCTZH0-JZGYNlaAjP2kqaluUIIUnC9qvbu9Plon7KRTzoNEuT4Va2cmL1eJAQy3mtPBu_u_sDDyYjnAMDxXPn7XrT0lw-kvAD890jl8e2puQens_IEKBpHABlsbEPX6sFY8OcGDqoRuBomu9xQ2")]
    public void VerifiesTheCookbookExamples(JwtAlgorithm algorithm, string header, string signature)
    {
        byte[] data = Encoding.ASCII.GetBytes(header + "." + BookText), bytes = SecretText.Base64Url(signature)!;
        Assert.True(Keys(BookKeys).Verify(algorithm, "bilbo.baggins@hobbiton.example", data, bytes));
        Assert.False(Keys(BookKeys).Verify(algorithm, "frodo", data, bytes));
        bytes[0] ^= 1;
        Assert.False(Keys(BookKeys).Verify(algorithm, "bilbo.baggins@hobbiton.example", data, bytes));
    }

    [Fact]
    public void ComputesTheSharedSecretCookbookExample()
    {
        const string header = "eyJhbGciOiJIUzI1NiIsImtpZCI6IjAxOGMwYWU1LTRkOWItNDcxYi1iZmQ2LWVlZjMxNGJjNzAzNyJ9";
        byte[] secret = JwtAlgorithms.Secret(HS256, "hJtXIZ2uSN5kbQfbtTNWbpdmhkV8FJG-Onbc6mxCcYg", SecretEncoding.Base64Url);
        Assert.Equal("s0h6KThzkfBBBkLspW1h84VsJZFTsPPqMDA7g1Md7p0", SecretText.ToBase64Url(
            JwtAlgorithms.Hmac(HashAlgorithmName.SHA256, secret, Encoding.ASCII.GetBytes(header + "." + BookText))));
    }

    private static JwtRules Rules(string issuer = Issuer, string audience = Audience, params JwtAlgorithm[] algorithms) =>
        new() { Issuer = issuer, Audience = audience, Algorithms = algorithms, ToleranceSeconds = 60 };

    private static string Raw(string header, string claims, string signature = "AAAA") =>
        SecretText.ToBase64Url(Encoding.UTF8.GetBytes(header)) + "." + SecretText.ToBase64Url(Encoding.UTF8.GetBytes(claims)) + "." + signature;

    private static string Refusal(Action action) => Assert.Throws<SignatureRejectedException>(action).Message;

    [Theory]
    [InlineData("none")]
    [InlineData("None")]
    [InlineData("")]
    [InlineData("rs256")]
    [InlineData("HS256")]
    [InlineData("RS384")]
    [InlineData("0")]
    public void OnlyTheListOfTheAuthorChoosesTheAlgorithm(string name)
    {
        string header = JsonSerializer.Serialize(new { alg = name });
        Assert.Equal("The token uses an algorithm that is not allowed.", Refusal(() => JwtToken.Read(Raw(header, "{}"), [RS256, ES256])));
        Assert.Equal("The token uses an algorithm that is not allowed.", Refusal(() => JwtToken.Read(Raw(header, "{}", ""), [RS256, ES256])));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"alg":null}""")]
    [InlineData("""{"alg":["RS256"]}""")]
    public void AHeaderWithoutAnAlgorithmIsRefused(string header) =>
        Assert.Equal("The token uses an algorithm that is not allowed.", Refusal(() => JwtToken.Read(Raw(header, "{}"), [RS256])));

    [Fact]
    public void RefusesATokenWithoutASignatureOrWithAnUnknownExtension()
    {
        Assert.Equal("The token has no signature.", Refusal(() => JwtToken.Read(Raw("""{"alg":"RS256"}""", "{}", ""), [RS256])));
        Assert.Equal("The token needs an extension that is not supported.",
            Refusal(() => JwtToken.Read(Raw("""{"alg":"RS256","crit":["b64"],"b64":false}""", "{}"), [RS256])));
    }

    public static TheoryData<string?> Malformed => new()
    {
        null, "", ".", "..", "a.b", "a.b.c.d", "Bearer " + RfcRs256, RfcRs256 + "=", RfcRs256 + "\n", " " + RfcRs256, RfcRs256.Replace('-', '+'),
        Raw("""{"alg":"HS256","alg":"RS256"}""", "{}"), Raw("[]", "{}"), Raw("not json", "{}"), Raw("""{"alg":"RS256"} {}""", "{}"),
        Raw("""{"alg":"RS256"}""", "{}", "AB"), Raw("""{"alg":"\ud800"}""", "{}"),
        "gA.e30.AAAA", new string('a', JwtToken.MaxLength) + ".b.c"
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void RefusesTextThatIsNoToken(string? text) =>
        Assert.Equal("The text is not a signed JSON Web Token.", Refusal(() => JwtToken.Read(text, [RS256])));

    private static string Claims(string more) => $$"""{"iss":"{{Issuer}}","aud":"{{Audience}}"{{more}}}""";

    private static DateTimeOffset Check(string claims, double late = 0)
    {
        var token = JwtToken.Read(Raw("""{"alg":"RS256"}""", claims), [RS256]);
        token.CheckClaims(Rules(), Now.AddSeconds(late));
        return token.ExpiresAt;
    }

    [Fact]
    public void ChecksTheLifetimeWithTheTolerance()
    {
        long now = Now.ToUnixTimeSeconds();
        string claims = Claims($",\"exp\":{now}.5,\"nbf\":{now}");
        Assert.Equal(Now.AddSeconds(0.5), Check(claims));
        Check(claims, late: 60);
        Check(claims, late: -60);
        Assert.Equal("The token has expired.", Refusal(() => Check(claims, late: 61)));
        Assert.Equal("The token is not valid yet.", Refusal(() => Check(claims, late: -61)));
        Assert.Equal("The token has no expiry time.", Refusal(() => Check(Claims(""))));
        foreach (string bad in new[] { "\"1\"", "null", "-1", "1e300", "253402300800", "{}" })
            Assert.Equal("The time exp in the token is not valid.", Refusal(() => Check(Claims(",\"exp\":" + bad))));
        Check(Claims(",\"exp\":253402300799"));
    }

    [Theory]
    [InlineData("""{"iss":"https://issuer.example.org/","aud":"orders","exp":9999999999}""", "The token has another issuer.")]
    [InlineData("""{"iss":["https://issuer.example.org"],"aud":"orders","exp":9999999999}""", "The token has another issuer.")]
    [InlineData("""{"aud":"orders","exp":9999999999}""", "The token has another issuer.")]
    [InlineData("""{"iss":"https://issuer.example.org","exp":9999999999}""", "The token is for another audience.")]
    [InlineData("""{"iss":"https://issuer.example.org","aud":"Orders","exp":9999999999}""", "The token is for another audience.")]
    [InlineData("""{"iss":"https://issuer.example.org","aud":["a","b",7],"exp":9999999999}""", "The token is for another audience.")]
    [InlineData("""{"iss":"https://issuer.example.org","aud":{"orders":1},"exp":9999999999}""", "The token is for another audience.")]
    [InlineData("""{"iss":"x","iss":"https://issuer.example.org","aud":"orders","exp":9999999999}""", "The text is not a signed JSON Web Token.")]
    [InlineData("[]", "The text is not a signed JSON Web Token.")]
    public void RefusesClaimsForAnotherReceiver(string claims, string reason) => Assert.Equal(reason, Refusal(() => Check(claims)));

    [Fact]
    public void OneOfSeveralAudiencesIsEnough() =>
        Check($$"""{"iss":"{{Issuer}}","aud":["billing","{{Audience}}"],"exp":9999999999}""");

    [Theory]
    [InlineData("RS256", RS256)]
    [InlineData("RS256, ES256 RS256", RS256, ES256)]
    [InlineData("HS512", HS512)]
    public void ReadsTheAllowList(string list, params JwtAlgorithm[] expected) => Assert.Equal(expected, JwtRules.Allow(list));

    [Theory]
    [InlineData(null)]
    [InlineData(" ,")]
    [InlineData("none")]
    [InlineData("RS256,none")]
    [InlineData("rs256")]
    [InlineData("3")]
    [InlineData("RS256,HS256")]
    public void RefusesAnUnsafeAllowList(string? list) => Assert.Throws<SignatureSettingsException>(() => JwtRules.Allow(list));

    [Fact]
    public void APublicKeyIsNeverASharedSecret()
    {
        using var rsa = RSA.Create(2048);
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=synthetic", curve, HashAlgorithmName.SHA256).CreateSelfSigned(Now, Now.AddDays(1));
        static void Refuse(string text, SecretEncoding encoding) => Assert.Contains("key document",
            Assert.Throws<SignatureSettingsException>(() => JwtAlgorithms.Secret(HS256, text, encoding)).Message);
        string[] texts =
        [
            rsa.ExportSubjectPublicKeyInfoPem(), rsa.ExportRSAPublicKeyPem(), certificate.ExportCertificatePem(), RfcRsaKey, $$"""{"keys":[{{RfcEcKey}}]}""",
            "\uFEFF" + RfcEcKey
        ];
        foreach (string text in texts) Refuse(text, SecretEncoding.Utf8);
        byte[][] keys =
        [
            .. texts.Select(Encoding.UTF8.GetBytes), rsa.ExportSubjectPublicKeyInfo(), rsa.ExportRSAPublicKey(), curve.ExportSubjectPublicKeyInfo(), certificate.RawData
        ];
        foreach (byte[] key in keys)
        {
            string base64 = Convert.ToBase64String(key), url = SecretText.ToBase64Url(key), hex = Convert.ToHexString(key);
            Refuse(base64, SecretEncoding.Base64);
            Refuse(url, SecretEncoding.Base64Url);
            Refuse(hex, SecretEncoding.Hex);
            // The author forgot the encoding. Then the secret is the text, which is as public as the key.
            foreach (string text in new[] { base64, base64.TrimEnd('='), url, hex, Convert.ToBase64String(key, Base64FormattingOptions.InsertLineBreaks) + "\n" })
                Refuse(text, SecretEncoding.Utf8);
        }
    }

    [Fact]
    public void EveryOtherSecretIsAccepted()
    {
        var random = new Random(50);
        // The last ones start like the DER form of a key.
        byte[][] secrets = [.. Enumerable.Range(0, 200).Select(_ => { var bytes = new byte[32 + random.Next(64)]; random.NextBytes(bytes); return bytes; }),
            new byte[32], [0x30, 30, .. new byte[30]], [0x30, 30, 0x30, 2, 5, 0, 4, 24, .. new byte[24]]];
        foreach (byte[] secret in secrets)
        {
            Assert.Equal(secret, JwtAlgorithms.Secret(HS256, Convert.ToBase64String(secret), SecretEncoding.Base64));
            Assert.Equal(secret, JwtAlgorithms.Secret(HS256, SecretText.ToBase64Url(secret), SecretEncoding.Base64Url));
            Assert.Equal(secret, JwtAlgorithms.Secret(HS256, Convert.ToHexString(secret), SecretEncoding.Hex));
            string text = Convert.ToBase64String(secret);
            Assert.Equal(Encoding.UTF8.GetBytes(text), JwtAlgorithms.Secret(HS256, text, SecretEncoding.Utf8));
        }
    }

    [Fact]
    public void ASharedSecretCanStartLikeJson()
    {
        foreach (string secret in new[] { "{k9#Vt\"7!pQ-x2&mZ_r4:Lw8+Hc6@Nf0", """{"a":"synthetic","b":"synthetic-text"}""", "{}" + new string('x', 30) })
            Assert.Equal(Encoding.UTF8.GetBytes(secret), JwtAlgorithms.Secret(HS256, secret, SecretEncoding.Utf8));
        foreach (string key in new[] { $$"""{"keys":[{{RfcRsaKey}}]}""", " " + RfcEcKey, $$"""{"keys":[{{RfcRsaKey}},],} // key""" })
            Assert.Throws<SignatureSettingsException>(() => JwtAlgorithms.Secret(HS256, key, SecretEncoding.Utf8));
    }

    [Theory]
    [InlineData(HS256, 32)]
    [InlineData(HS384, 48)]
    [InlineData(HS512, 64)]
    public void ASharedSecretIsAsLongAsTheHash(JwtAlgorithm algorithm, int bytes)
    {
        Assert.Equal(bytes, JwtAlgorithms.Secret(algorithm, new string('x', bytes), SecretEncoding.Utf8).Length);
        Assert.Throws<SignatureSettingsException>(() => JwtAlgorithms.Secret(algorithm, new string('x', bytes - 1), SecretEncoding.Utf8));
        Assert.Equal(bytes, JwtAlgorithms.Secret(algorithm, new string('0', bytes * 2), SecretEncoding.Hex).Length);
        Assert.Throws<SignatureSettingsException>(() => JwtAlgorithms.Secret(algorithm, new string('0', bytes * 2 - 2), SecretEncoding.Hex));
    }

    private static byte[] Sign(JwtAlgorithm algorithm, byte[] data, string? secret = null, string? pem = null) =>
        SigningInput.Sign(algorithm, data, secret, SecretEncoding.Utf8, pem, null, null, null, default);

    [Theory]
    [InlineData(PS256)]
    [InlineData(PS384)]
    [InlineData(PS512)]
    [InlineData(RS256)]
    [InlineData(RS384)]
    [InlineData(RS512)]
    [InlineData(ES256)]
    [InlineData(ES384)]
    [InlineData(ES512)]
    [InlineData(HS256)]
    [InlineData(HS384)]
    [InlineData(HS512)]
    public void EachAlgorithmSignsATokenThatItVerifies(JwtAlgorithm algorithm)
    {
        string? pem = null, publicPem = null;
        if (algorithm.IsCurve())
        {
            using var key = ECDsa.Create(algorithm == ES256 ? ECCurve.NamedCurves.nistP256 : algorithm == ES384 ? ECCurve.NamedCurves.nistP384 : ECCurve.NamedCurves.nistP521);
            (pem, publicPem) = (key.ExportPkcs8PrivateKeyPem(), key.ExportSubjectPublicKeyInfoPem());
        }
        else if (!algorithm.IsSecret())
        {
            using var key = RSA.Create(2048);
            (pem, publicPem) = (key.ExportRSAPrivateKeyPem(), key.ExportSubjectPublicKeyInfoPem());
        }
        string text = JwtToken.Create(algorithm, "key-1", Issuer, "robot", Audience, """{"scope":"read \"all\"","roles":["a","b"]}""", 300, Now,
            data => Sign(algorithm, data, pem == null ? Secret : null, pem));
        var token = JwtToken.Read(text, [algorithm]);
        Assert.Equal("key-1", token.KeyId);
        if (publicPem != null) Assert.True(JwtPublicKey.FromPem(publicPem).Verify(algorithm, token.Data, token.Signature));
        else Assert.Equal(Sign(algorithm, token.Data, Secret), token.Signature);
        token.CheckClaims(Rules(), Now);
        Assert.Equal(Now.AddSeconds(300), token.ExpiresAt);
        using var claims = JsonDocument.Parse(token.ClaimsJson);
        Assert.Equal("read \"all\"", claims.RootElement.GetProperty("scope"u8).GetString());
        Assert.Equal("robot", claims.RootElement.GetProperty("sub"u8).GetString());
        Assert.Equal(Now.ToUnixTimeSeconds(), claims.RootElement.GetProperty("iat"u8).GetInt64());
        Assert.NotEqual(Guid.Empty, claims.RootElement.GetProperty("jti"u8).GetGuid());
        Assert.Equal(8, claims.RootElement.EnumerateObject().Count());
        Assert.Equal($$"""{"alg":"{{algorithm}}","typ":"JWT","kid":"key-1"}""", token.HeaderJson);
    }

    [Theory]
    [InlineData("""{"iss":"other"}""")]
    [InlineData("""{"exp":1}""")]
    [InlineData("""{"a":1,"a":2}""")]
    [InlineData("[1]")]
    [InlineData("{")]
    public void RefusesClaimsThatAreSetTwiceOrAreNoObject(string json) =>
        Assert.Throws<SignatureSettingsException>(() => JwtToken.Create(HS256, null, Issuer, null, null, json, 300, Now, data => Sign(HS256, data, Secret)));

    [Fact]
    public void TheAuthorCanSetTheOtherTimesAndTheId()
    {
        var token = JwtToken.Read(JwtToken.Create(HS256, null, null, null, null, """{"iat":5,"jti":"one"}""", 300, Now, data => Sign(HS256, data, Secret)), [HS256]);
        Assert.Equal($$"""{"iat":5,"jti":"one","exp":{{Now.ToUnixTimeSeconds() + 300}}}""", token.ClaimsJson);
    }

    [Fact]
    public void AKeyOfAnotherKindCannotSign()
    {
        using var small = RSA.Create(1024);
        using var rsa = RSA.Create(2048);
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        void Refuse(JwtAlgorithm algorithm, string? secret = null, string? pem = null)
        {
            var error = Assert.Throws<SignatureSettingsException>(() => Sign(algorithm, [1], secret, pem));
            Assert.Null(error.InnerException);
        }
        Refuse(RS256, pem: small.ExportPkcs8PrivateKeyPem());
        Refuse(ES256, pem: curve.ExportPkcs8PrivateKeyPem());
        Refuse(ES256, pem: rsa.ExportPkcs8PrivateKeyPem());
        Refuse(RS256, pem: curve.ExportPkcs8PrivateKeyPem());
        Refuse(RS256, pem: rsa.ExportSubjectPublicKeyInfoPem());
        Refuse(RS256, pem: "not a key");
        Refuse(RS256, pem: rsa.ExportEncryptedPkcs8PrivateKeyPem("password", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)));
        Refuse(HS256, pem: rsa.ExportPkcs8PrivateKeyPem());
        Refuse(HS256, secret: rsa.ExportPkcs8PrivateKeyPem());
        Refuse(RS256, secret: Secret);
        Refuse(RS256);
        Refuse(HS256, Secret, rsa.ExportPkcs8PrivateKeyPem());
        Refuse((JwtAlgorithm)99, secret: Secret);
    }

    [Fact]
    public void LeavesUnusableKeysOutOfASet()
    {
        string rsa = RfcRsaKey.Trim()[1..^1];
        Assert.NotNull(JwtKeySet.Parse(Encoding.UTF8.GetBytes($$"""{"keys":[7,{"kty":"OKP","crv":"Ed25519","x":"AA"},{{{rsa}}}]}""")));
        foreach (string unusable in new[]
        {
            """{"keys":[]}""", """{"keys":{}}""", "[]", "", "{", """{"kty":"oct","k":"AyM1SysPpbyDfgZld3umj1qzKObwVMkoqQ"}""",
            $$"""{{{rsa}},"use":"enc"}""", $$"""{{{rsa}},"key_ops":["encrypt"]}""", """{"kty":"RSA","n":"AQAB"}""",
            """{"kty":"RSA","n":"AQAB","e":"AQABAQABAQABAQAB"}""", """{"kty":"EC","crv":"secp256k1","x":"AA","y":"AA"}""",
            """{"kty":"EC","crv":"P-256","x":"AQ","y":"AQ"}""",
            $$"""{"keys":[{{string.Join(',', Enumerable.Repeat(RfcEcKey, 101))}}]}"""
        })
            Assert.Null(JwtKeySet.Parse(Encoding.UTF8.GetBytes(unusable)));

        var token = JwtToken.Read(RfcRs256, [RS256]);
        Assert.True(Verify(Keys($$"""{{{rsa}},"alg":"RS256","key_ops":["verify"]}"""), token));
        Assert.False(Verify(Keys($$"""{{{rsa}},"alg":"PS256"}"""), token));
    }

    [Fact]
    public void AnUnusableKeyVerifiesNothingAndHidesNoOther()
    {
        static string Number(int length, byte last) => SecretText.ToBase64Url([.. new byte[length - 1], last]);
        string modulus = SecretText.ToBase64Url([.. Enumerable.Repeat((byte)255, 256)]);
        var unusable = new List<JwtPublicKey>();
        foreach (string key in new[]
        {
            // Two points that are not on the curve, and RSA numbers that cannot be a key.
            $$"""{"kty":"EC","crv":"P-256","x":"{{Number(32, 1)}}","y":"{{Number(32, 1)}}"}""", $$"""{"kty":"EC","crv":"P-521","x":"{{Number(66, 1)}}","y":"{{Number(66, 1)}}"}""",
            $$"""{"kty":"RSA","n":"{{Number(256, 0)}}","e":"AQAB"}""", """{"kty":"RSA","n":"AA","e":"AQAB"}""", $$"""{"kty":"RSA","n":"{{modulus}}","e":"AQAB"}"""
        })
            unusable.AddRange(Keys(key).Keys);
        // Each system throws PlatformNotSupportedException for a curve that it does not know. Windows does so for a broken point too.
        var unknown = new JwtPublicKey(null, new ECParameters
        {
            Curve = ECCurve.CreateFromValue("1.2.840.10045.3.1.127"), Q = new() { X = new byte[32], Y = new byte[32] }
        });
        Assert.False(unknown.Fits(ES256));
        unusable.Add(unknown);

        foreach (var (text, key, algorithm) in new[] { (RfcRs256, RfcRsaKey, RS256), (RfcEs256, RfcEcKey, ES256) })
        {
            var token = JwtToken.Read(text, [algorithm]);
            Assert.All(unusable, item => Assert.False(item.Verify(algorithm, token.Data, token.Signature)));
            Assert.True(Verify(new([.. unusable, .. Keys(key).Keys]), token));
            Assert.False(Verify(new([.. unusable]), token));
        }
    }

    [Fact]
    public void AnRsaKeyWithTheExponentOneVerifiesNothing()
    {
        using var rsa = RSA.Create(2048);
        byte[] data = [1, 2, 3];
        // The padded hash of RFC 8017, section 9.2. It is its own signature if the exponent is 1.
        byte[] info = [.. Convert.FromHexString("3031300D060960864801650304020105000420"), .. SHA256.HashData(data)];
        byte[] forged = [0, 1, .. Enumerable.Repeat((byte)0xFF, 256 - 3 - info.Length), 0, .. info];
        foreach (byte[] exponent in new byte[][] { [1], [0, 0, 1], [0] })
        {
            var key = new JwtPublicKey(rsa.ExportParameters(false) with { Exponent = exponent }, null);
            Assert.False(key.Verify(RS256, data, forged));
            Assert.False(key.Fits(RS256));
        }
    }

    [Fact]
    public void AWeakKeyInASetVerifiesNothing()
    {
        using var weak = RSA.Create(1024);
        var token = JwtToken.Read(JwtToken.Create(RS256, null, Issuer, null, Audience, null, 300, Now,
            data => weak.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)), [RS256]);
        Assert.False(JwtPublicKey.FromPem(weak.ExportSubjectPublicKeyInfoPem()).Verify(RS256, token.Data, token.Signature));
    }

    [Fact]
    public void APublicKeyInputTakesNoPrivateKey()
    {
        using var rsa = RSA.Create(2048);
        Assert.Contains("private key", Assert.Throws<SignatureSettingsException>(() => JwtPublicKey.FromPem(rsa.ExportPkcs8PrivateKeyPem())).Message);
        Assert.Throws<SignatureSettingsException>(() => JwtPublicKey.FromPem("text"));
    }

    [Fact]
    public void AKeyOnAnUnknownCurveIsAWrongSetting()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] der = key.ExportSubjectPublicKeyInfo(), curve = [0x2A, 0x86, 0x48, 0xCE, 0x3D, 3, 1, 7];
        der[der.AsSpan().IndexOf(curve) + curve.Length - 1] = 0x7F;
        var error = Assert.Throws<SignatureSettingsException>(() => JwtPublicKey.FromPem(PemEncoding.WriteString("PUBLIC KEY", der)));
        Assert.Equal("The public key is not a usable PEM public key or JSON Web Key Set.", error.Message);
    }
}
