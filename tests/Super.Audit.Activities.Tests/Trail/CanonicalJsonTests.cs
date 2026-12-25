using System.Text;
using Super.Shared;
using Xunit;

namespace Super.Audit.Activities.Tests;

public sealed class CanonicalJsonTests
{
    private static string From(string json) => Encoding.UTF8.GetString(CanonicalJson.From(json));

    // RFC 8785, section 3.2.2 and 3.2.3.
    [Fact]
    public void TheExampleOfTheStandardHasItsPublishedForm() => Assert.Equal(
        """{"literals":[null,true,false],"numbers":[333333333.3333333,1e+30,4.5,0.002,1e-27],"string":"€$\u000f\nA'B\"\\\\\"/"}""",
        From("""
            {
              "numbers": [333333333.33333329, 1E30, 4.50, 2e-3, 0.000000000000000000000000001],
              "string": "\u20ac$\u000F\u000aA'\u0042\u0022\u005c\\\"\/",
              "literals": [null, true, false]
            }
            """));

    [Fact]
    public void NamesAreSortedByTheirUtf16CodeUnits()
    {
        string sorted = From("""
            {"\u20ac":"Euro Sign","\r":"Carriage Return","\ufb33":"Hebrew Letter Dalet With Dagesh","1":"One",
             "\ud83d\ude00":"Emoji: Grinning Face","\u0080":"Control","\u00f6":"Latin Small Letter O With Diaeresis"}
            """);
        int[] places = [.. new[] { "Carriage", "One", "Control", "Latin", "Euro", "Emoji", "Hebrew" }.Select(text => sorted.IndexOf(text, StringComparison.Ordinal))];
        Assert.DoesNotContain(-1, places);
        Assert.Equal(places.Order(), places);
    }

    // RFC 8785, appendix B.
    [Theory]
    [InlineData(0x0000000000000000, "0")]
    [InlineData(0x8000000000000000, "0")]
    [InlineData(0x0000000000000001, "5e-324")]
    [InlineData(0x8000000000000001, "-5e-324")]
    [InlineData(0x7fefffffffffffff, "1.7976931348623157e+308")]
    [InlineData(0xffefffffffffffff, "-1.7976931348623157e+308")]
    [InlineData(0x4340000000000000, "9007199254740992")]
    [InlineData(0xc340000000000000, "-9007199254740992")]
    [InlineData(0x4430000000000000, "295147905179352830000")]
    [InlineData(0x44b52d02c7e14af5, "9.999999999999997e+22")]
    [InlineData(0x44b52d02c7e14af6, "1e+23")]
    [InlineData(0x44b52d02c7e14af7, "1.0000000000000001e+23")]
    [InlineData(0x444b1ae4d6e2ef4e, "999999999999999700000")]
    [InlineData(0x444b1ae4d6e2ef4f, "999999999999999900000")]
    [InlineData(0x444b1ae4d6e2ef50, "1e+21")]
    [InlineData(0x3eb0c6f7a0b5ed8c, "9.999999999999997e-7")]
    [InlineData(0x3eb0c6f7a0b5ed8d, "0.000001")]
    [InlineData(0x41b3de4355555553, "333333333.3333332")]
    [InlineData(0x41b3de4355555554, "333333333.33333325")]
    [InlineData(0x41b3de4355555555, "333333333.3333333")]
    [InlineData(0x41b3de4355555556, "333333333.3333334")]
    [InlineData(0x41b3de4355555557, "333333333.33333343")]
    [InlineData(0xbecbf647612f3696, "-0.0000033333333333333333")]
    [InlineData(0x43143ff3c1cb0959, "1424953923781206.2")]
    public void NumbersHaveTheirPublishedForm(ulong bits, string expected)
    {
        var text = new StringBuilder();
        CanonicalJson.Write(BitConverter.UInt64BitsToDouble(bits), text);
        Assert.Equal(expected, text.ToString());
        Assert.Equal(expected, From(expected));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{} {}")]
    [InlineData("{\"a\":1,\"a\":2}")]
    [InlineData("{\"a\":1,\"\\u0061\":2}")]
    [InlineData("\"\\ud83d\"")]
    [InlineData("1e999")]
    [InlineData("NaN")]
    [InlineData("[1,]")]
    [InlineData("// comment\n1")]
    public void AnythingWithoutExactlyOneFormIsRefused(string json) => Assert.Throws<FormatException>(() => From(json));

    [Fact]
    public void BytesThatAreNotUtf8AndDeepNestingAreRefused()
    {
        Assert.Throws<FormatException>(() => CanonicalJson.From(new byte[] { (byte)'"', 0xC3, (byte)'"' }));
        Assert.Throws<FormatException>(() => From(new string('[', 65) + new string(']', 65)));
    }
}
