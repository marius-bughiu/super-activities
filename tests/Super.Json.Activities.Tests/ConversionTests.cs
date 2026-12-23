using System.Numerics;
using Newtonsoft.Json.Linq;
using Xunit;
using static Super.Json.Activities.Tests.Workflow;

namespace Super.Json.Activities.Tests;

public sealed class ConversionTests
{
    // The input is one JSON value. A JObject from .NET code can also hold a Decimal.
    private static T Convert<T>(object value) => Assert.IsType<T[]>(Run(new QueryJson<T>(),
        ("Document", value is string text ? $"[{text}]" : new JArray(value)), ("Query", "$[0]"))["Values"])[0];

    private static void Refuses<T>(object value)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Convert<T>(value));
        Assert.StartsWith("Match 1 is a JSON ", error.Message);
        Assert.Null(error.InnerException);
    }

    [Theory]
    [InlineData("\"12,50\"")]
    [InlineData("\"1,234.5\"")]
    [InlineData("\"1,5\"")]
    [InlineData("\" 1\"")]
    [InlineData("\"+1\"")]
    [InlineData("\"007\"")]
    [InlineData("\"1.\"")]
    [InlineData("\"0x10\"")]
    [InlineData("\"NaN\"")]
    [InlineData("\"\u0661\"")]
    [InlineData("\"\"")]
    [InlineData("\"1e999999999999\"")]
    [InlineData("\"1\\n\"")]
    [InlineData("true")]
    public void RefusesTextThatIsNotAJsonNumber(string value)
    {
        Refuses<decimal>(value);
        Refuses<double>(value);
        Refuses<int>(value);
        Refuses<BigInteger>(value);
        Refuses<decimal[]>($"[1,{value}]");
        Refuses<List<double>>($"[1,{value}]");
        Refuses<Dictionary<string, int?>>($$"""{"a":{{value}}}""");
    }

    [Fact]
    public void ReadsTextThatIsAJsonNumber()
    {
        Assert.Equal(-12.5m, Convert<decimal>("\"-12.5\""));
        Assert.Equal(1250d, Convert<double>("\"1.25e3\""));
        Assert.Equal(1250, Convert<int>("\"1.25E+3\""));
        Assert.Equal(0, Convert<int>("\"-0.0\""));
        Assert.Equal(12345678901234567.89m, Convert<decimal>("\"12345678901234567.89\""));
    }

    [Fact]
    public void KeepsEveryDigitOfANumberOrFails()
    {
        // Json.NET keeps only 15 digits of a double.
        Assert.Equal(1234567890123.456m, Convert<decimal>("1234567890123.456"));
        Assert.Equal(12345678901234568m, Convert<decimal>("12345678901234567.89"));
        Assert.Equal(0.1m, Convert<decimal>("0.1"));
        Assert.Equal(0.1f, Convert<float>("0.1"));
        Assert.Equal(1e23, Convert<double>("\"1e23\""));
        Assert.Equal(5e-324, Convert<double>("5e-324"));
        Assert.Equal(double.MaxValue, Convert<double>("1.7976931348623157e308"));
        Assert.Equal(BigInteger.Pow(10, 300), Convert<BigInteger>("1e300"));
        Assert.Equal(ulong.MaxValue, Convert<ulong>("18446744073709551615"));
        Assert.Equal(9007199254740992d, Convert<double>("9007199254740992"));
        Refuses<double>("9007199254740993");
        Refuses<float>("16777217");
        Refuses<float>("1e300");
        Refuses<double>(12345678901234567.89m);
        Refuses<decimal>("1e-40");
        Refuses<decimal>("1e300");
        Refuses<decimal>("\"0.12345678901234567890123456789012345\"");
        Refuses<int>("2147483648");
        Refuses<uint>("-1");
    }

    [Fact]
    public void ChecksValuesInsideCollections()
    {
        Assert.Equal([1, 2], Convert<int[]>("[1.0,\"2\"]"));
        Assert.Equal([1, null], Convert<List<int?>>("[1,null]"));
        Assert.Equal(["1", "true", "2.50", "[1]"], Convert<string[]>("[1,true,\"2.50\",[1]]"));
        Assert.Null(Convert<string[]>("[null]")[0]);
        Refuses<int[]>("[1.5,2.7]");
        Refuses<List<int>>("[1.5]");
        Refuses<int[]>("[1,null]");
        Refuses<Dictionary<string, long>>("""{"a":1,"b":2.5}""");
        Refuses<List<bool>>("[1]");
        Refuses<int[]>("[[1]]");
    }

    [Fact]
    public void ReadsEnumerationsAndOtherScalarsWithoutRounding()
    {
        Assert.Equal(DayOfWeek.Friday, Convert<DayOfWeek>("5"));
        Assert.Equal(DayOfWeek.Friday, Convert<DayOfWeek?>("\"friday\""));
        Assert.Equal('A', Convert<char>("\"A\""));
        Assert.True(Convert<bool>("\"true\""));
        Assert.Equal(new Uri("https://example.test/"), Convert<Uri>("\"https://example.test/\""));
        Refuses<DayOfWeek>("2.5");
        Refuses<DayOfWeek>("4294967297");
        Refuses<DayOfWeek>("true");
        Refuses<char>("65");
        Refuses<bool>("\"yes\"");
    }

    [Theory]
    [InlineData("03.04.2026")]
    [InlineData("03/04/2026")]
    [InlineData("4 March 2026")]
    [InlineData("2026-3-4")]
    [InlineData("2026-03-04 10:00")]
    [InlineData("2026-03-04T10:00:00.123456789Z")]
    [InlineData("20260304")]
    [InlineData("10:00")]
    public void RefusesADateThatIsNotIso8601(string value)
    {
        Refuses<DateTime>($"\"{value}\"");
        Refuses<DateTimeOffset>($"\"{value}\"");
        Refuses<DateTime[]>($"[\"{value}\"]");
        Refuses<DateTime>("20260304");
    }

    [Fact]
    public void ReadsIsoDates()
    {
        Assert.Equal(new DateTime(2026, 3, 4), Convert<DateTime>("\"2026-03-04\""));
        Assert.Equal(new DateTime(2026, 3, 4, 10, 30, 0), Convert<DateTime>("\"2026-03-04T10:30\""));
        var utc = Convert<DateTime>("\"2026-03-04T10:30:00.1234567Z\"");
        Assert.Equal((new DateTime(2026, 3, 4, 10, 30, 0).AddTicks(1234567), DateTimeKind.Utc), (utc, utc.Kind));
        var local = Convert<DateTime>("\"2026-03-04T10:30:00+05:00\"");
        Assert.Equal((new DateTime(2026, 3, 4, 5, 30, 0), DateTimeKind.Local), (local.ToUniversalTime(), local.Kind));
        var offset = Convert<DateTimeOffset>("\"2026-03-04T10:30:00-03:30\"");
        Assert.Equal((new DateTime(2026, 3, 4, 10, 30, 0), TimeSpan.FromHours(-3.5)), (offset.DateTime, offset.Offset));
    }

    [Theory]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public void KeepsDatesOfAToken(DateTimeKind kind)
    {
        var expected = new DateTime(2026, 3, 4, 10, 30, 0, kind).AddTicks(1234567);
        var date = Convert<DateTime>(expected);
        Assert.Equal((expected, kind), (date, date.Kind));
        var offset = new DateTimeOffset(2026, 3, 4, 10, 30, 0, TimeSpan.FromHours(5));
        Assert.Equal((offset, offset.Offset), (Convert<DateTimeOffset>(offset), Convert<DateTimeOffset>(offset).Offset));
    }

    [Fact]
    public void TreatsANullStringOfJsonNetAsNull()
    {
        var value = new JValue((string?)null);
        Assert.Equal(JTokenType.String, value.Type);
        Assert.Null(Convert<int?>(value));
        Assert.Null(Convert<string>(value));
        Refuses<int>(value);
    }
}
