using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace Super.DataProtection.Activities.Tests;

public sealed class TokenTests
{
    private const string Address = "ana@example.org";

    public sealed record Vector(string Key, string KeyId, string Context, string Value, string Token);

    public static TheoryData<Vector> Vectors => new(JsonSerializer.Deserialize<Vector[]>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Vectors", "tokens.json")),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!);

    // tokens.py computes the file without this code. Stored tokens depend on every byte.
    [Theory]
    [MemberData(nameof(Vectors))]
    public void MatchesTheIndependentTestVectors(Vector vector)
    {
        Assert.Equal(vector.Token, Make.Tokenize(vector.Value, vector.Context, vector.Key, vector.KeyId));
        Assert.Equal(vector.Value, Make.Detokenize(vector.Token, vector.Context, vector.Key));
    }

    [Fact]
    public void HkdfMatchesTheFirstVectorOfRfc5869() => Assert.Equal(
        "3CB25F25FAACD57A90434F64D0362F2A2D2D0A90CF1A5A4C5DB02D56ECC4C5BF34007208D5B887185865",
        Convert.ToHexString(HKDF.DeriveKey(HashAlgorithmName.SHA256, Enumerable.Repeat((byte)0x0b, 22).ToArray(), 42,
            Convert.FromHexString("000102030405060708090a0b0c"), Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9"))));

    [Fact]
    public void EveryLengthRoundTripsAndLeaksOnlyItsNumberOfBlocks()
    {
        for (int length = 0; length <= 50; length++)
        {
            var value = new string('x', length);
            var token = Make.Tokenize(value);
            Assert.Equal(value, Make.Detokenize(token));
            Assert.Matches(@"\Asdt1\.k1\.[A-Za-z0-9_-]+\z", token);
            int bytes = 16 + 16 * (length / 16 + 1);
            Assert.Equal("sdt1.k1.".Length + (bytes * 4 + 2) / 3, token.Length);
        }
    }

    [Fact]
    public void OnlyTheSameValueKeyKeyIdAndContextGiveTheSameToken()
    {
        var token = Make.Tokenize(Address, "crm.email");
        Assert.Equal(token, Make.Tokenize(Address, "crm.email"));
        string[] others = [Make.Tokenize(Address), Make.Tokenize(Address, "crm.mail"), Make.Tokenize("Ana@example.org", "crm.email"),
            Make.Tokenize(Address, "crm.email", keyId: "k2"), Make.Tokenize(Address, "crm.email", Make.OtherKey)];
        Assert.Equal(6, others.Append(token).Select(one => one.Split('.')[2]).Distinct().Count());
        Assert.Equal(Make.Tokenize(Address), Make.Tokenize(Address, "", keyId: ""));
    }

    [Fact]
    public void TextCannotMoveBetweenTheKeyIdTheContextAndTheValue()
    {
        var tokens = new[] { ("k1", "ab", "c"), ("k1", "a", "bc"), ("k1a", "b", "c"), ("k1", "", "abc") }
            .Select(one => Make.Tokenize(one.Item3, one.Item2, keyId: one.Item1).Split('.')[2]);
        Assert.Equal(4, tokens.Distinct().Count());
    }

    [Fact]
    public void EveryChangeAndEveryWrongInputGivesTheSameError()
    {
        const string context = "crm.email";
        var token = Make.Tokenize(Address, context);
        var error = Assert.Throws<CryptographicException>(() => Make.Detokenize(token, context, Make.OtherKey));
        Assert.StartsWith("The token could not be restored.", error.Message);
        Assert.Null(error.InnerException);

        var changed = new List<string>
        {
            token.Replace(".k1.", ".k2."), token.Replace(".k1.", "."), token.Replace(".k1.", ".."), token.Replace(".k1.", ".k 1."),
            token[..^1], token[..^4], token[..8], token + "A", token + "=", token + " ", token + ".x", "sdt1.", "sdt1.k1.",
            Make.Tokenize(Address + " and more than one block", context)[..token.Length]
        };
        for (int i = 8; i < token.Length; i++) changed.Add(token[..i] + (token[i] == 'A' ? 'B' : 'A') + token[(i + 1)..]);
        foreach (var bad in changed)
            Assert.Equal(error.Message, Assert.Throws<CryptographicException>(() => Make.Detokenize(bad, context)).Message);
        foreach (var other in new[] { "", "crm.mail", "CRM.email" })
            Assert.Equal(error.Message, Assert.Throws<CryptographicException>(() => Make.Detokenize(token, other)).Message);
    }

    [Fact]
    public void OneTokenHasOnlyOneSpelling()
    {
        // 32 bytes leave two unused bits in the last Base64 character.
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        var token = Make.Tokenize(Address);
        int last = alphabet.IndexOf(token[^1]);
        for (int bits = 1; bits < 4; bits++)
            Assert.Throws<CryptographicException>(() => Make.Detokenize(token[..^1] + alphabet[last ^ bits]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ana@example.org")]
    [InlineData("[hmac:00]")]
    [InlineData(" sdt1.k1.AAAA")]
    [InlineData("SDT1.k1.AAAA")]
    [InlineData("sdt2.k1.AAAA")]
    [InlineData("sde1.k1.AAAA")] // Reserved for the envelope encryption of #56.
    public void OtherTextIsNotAToken(string text)
    {
        var error = Assert.Throws<FormatException>(() => Make.Detokenize(text));
        if (text.Length > 0) Assert.DoesNotContain(text, error.ToString());
    }

    [Theory]
    [InlineData("a.b")]
    [InlineData("a b")]
    [InlineData("é")]
    [InlineData("an-id-that-is-longer-than-32-chars")]
    public void KeyIdHasASmallAlphabet(string id) =>
        Assert.Equal("KeyId", Assert.Throws<ArgumentException>(() => Make.Tokenize(Address, keyId: id)).ParamName);

    [Fact]
    public void HalfASurrogatePairIsRejectedInsteadOfChanged()
    {
        var error = Assert.Throws<ArgumentException>(() => Make.Tokenize("private \ud83d"));
        Assert.Equal("Value", error.ParamName);
        Assert.Null(error.InnerException);
        Assert.Equal("Context", Assert.Throws<ArgumentException>(() => Make.Tokenize(Address, "\ud83d")).ParamName);
    }

    [Fact]
    public void MissingInputsNameTheProperty()
    {
        Assert.Equal("Value", Assert.Throws<ArgumentNullException>(() => Make.Tokenize(null!)).ParamName);
        Assert.Equal("Token", Assert.Throws<ArgumentNullException>(() => Make.Detokenize(null!)).ParamName);
        Assert.Equal("Value", Assert.Throws<ArgumentNullException>(() => Make.Hash(null!)).ParamName);
        Assert.Equal("Key", Assert.Throws<ArgumentNullException>(
            () => Make.Run(new TokenizeValue { Value = Address, Key = new(_ => null!) })).ParamName);
    }
}
