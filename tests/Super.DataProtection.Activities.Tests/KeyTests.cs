using System.Text;
using Xunit;

namespace Super.DataProtection.Activities.Tests;

public sealed class KeyTests
{
    public static TheoryData<string> Refused => new()
    {
        "", "not Base64!", "correct horse battery staple",
        Encode(new byte[16]), Encode(Bytes(31)), Encode(Bytes(33)), Encode(Bytes(64)),
        Convert.ToHexString(Bytes(32)),
        // Base64 of a password, a repeated block and an empty buffer.
        Encode(Encoding.ASCII.GetBytes("Tulip-River-4821-Tulip-River-482")),
        Encode([.. Bytes(15), .. Bytes(15), 0, 1]),
        Encode(new byte[32])
    };

    private static byte[] Bytes(int count) => Enumerable.Range(0, count).Select(i => (byte)i).ToArray();
    private static string Encode(byte[] key) => Convert.ToBase64String(key);

    [Theory]
    [MemberData(nameof(Refused))]
    public void EveryActivityRefusesAWeakKeyWithoutRepeatingIt(string key)
    {
        foreach (var run in new Action[]
        {
            () => Make.Tokenize("value", key: key), () => Make.Detokenize("sdt1.k1.AAAA", key: key), () => Make.Hash("value", key)
        })
        {
            var error = Assert.Throws<ArgumentException>(run);
            Assert.Equal("Key", error.ParamName);
            Assert.Contains("32 random bytes", error.Message);
            if (key.Length > 0) Assert.DoesNotContain(key, error.ToString());
        }
    }

    [Fact]
    public void AcceptsRandomKeysAndSpaceAroundTheText()
    {
        for (int i = 0; i < 200; i++)
            Assert.StartsWith("[hmac:", Make.Hash("value", Encode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))));
        Assert.Equal(Make.Hash("value"), Make.Hash("value", $" {Make.Key}\r\n"));
    }
}
