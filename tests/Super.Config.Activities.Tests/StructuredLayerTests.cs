using System.Text;
using Xunit;

namespace Super.Config.Activities.Tests;

public sealed class StructuredLayerTests
{
    [Fact]
    public void JsonFlattensMapsAndPreservesAssetsAndCompactRuleArrays()
    {
        var settings = Read("""
            {
              "Super": {
                "AppInsights.Enabled": true,
                "AppInsights.ClientSecret": "asset:Orders",
                "Extensions": {
                  "ActivityRules": [ { "type": "Order", "arguments": ["Id", "Amount"] } ]
                }
              },
              "Limit": 1234567890123456789012345,
              "Offset": -1.50e-7,
              "Message": "",
              "Ids": [1, 2, 3],
              "Labels": ["open", "closed"]
            }
            """);
        Assert.Equal(8, settings.Count);
        Assert.Equal("true", settings["Super.AppInsights.Enabled"]);
        Assert.Equal("asset:Orders", settings["Super.AppInsights.ClientSecret"]);
        Assert.Equal("""[{"type":"Order","arguments":["Id","Amount"]}]""", settings["Super.Extensions.ActivityRules"]);
        Assert.Equal("1234567890123456789012345", settings["Limit"]);
        Assert.Equal("-1.50e-7", settings["Offset"]);
        Assert.Equal("", settings["Message"]);
        Assert.Equal("[1,2,3]", settings["Ids"]);
        Assert.Equal("""["open","closed"]""", settings["Labels"]);
        Assert.False(settings.ContainsKey("ids"));
    }

    [Fact]
    public void YamlUsesScalarEventsWithoutGuessingDatesOrConvertingQuotedValues()
    {
        var settings = Read("""
            ---
            # One mapping with nested and dotted keys
            Orders:
              Queue: asset:OrderQueue
              Enabled: True
              Limits: [0, -3, 1.25, false, "true", '4', 0012]
              Status:
                - active
                - pending
              Deadline: 2026-03-04
              Message: |-
                Line one
                Line two
            Project.Empty: ""
            Literal: 'null'
            Other: []
            ...
            """, yaml: true);
        Assert.Equal("asset:OrderQueue", settings["Orders.Queue"]);
        Assert.Equal("true", settings["Orders.Enabled"]);
        Assert.Equal("""[0,-3,1.25,false,"true","4","0012"]""", settings["Orders.Limits"]);
        Assert.Equal("""["active","pending"]""", settings["Orders.Status"]);
        Assert.Equal("2026-03-04", settings["Orders.Deadline"]);
        Assert.Equal("Line one\nLine two", settings["Orders.Message"]);
        Assert.Equal("", settings["Project.Empty"]);
        Assert.Equal("null", settings["Literal"]);
        Assert.Equal("[]", settings["Other"]);
    }

    [Fact]
    public void YamlHasThreeSpellingsForTrueAndFalse()
    {
        var settings = Read("A: [true, True, TRUE, tRuE]\nB: [false, False, FALSE, fAlSe]\nC: nUlL", yaml: true);
        Assert.Equal("""[true,true,true,"tRuE"]""", settings["A"]);
        Assert.Equal("""[false,false,false,"fAlSe"]""", settings["B"]);
        Assert.Equal("nUlL", settings["C"]);
    }

    [Theory]
    [InlineData(false, """{"Name":"München"}""")]
    [InlineData(true, "Name: München")]
    public void ReadsFromTheCurrentPositionAndLeavesCallerStreamsOpen(bool yaml, string body)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("prefix\uFEFF" + body)) { Position = 6 };
        Assert.Equal("München", StructuredLayer.Read(stream, yaml)["Name"]);
        Assert.True(stream.CanRead);
        Assert.Empty(Read("{}", yaml));
    }

    [Theory]
    [InlineData("""{"A":1,"a":2}""")]
    [InlineData("""{"A":1,"\u0041":2}""")]
    [InlineData("""{"A":{"x":1},"A":{"y":2}}""")]
    [InlineData("""{"A":{"x":1},"a.X":2}""")]
    [InlineData("""{"A":1,"a.child":2}""")]
    [InlineData("""{"a.child":2,"A":[1]}""")]
    [InlineData("""{"A":{}}""")]
    [InlineData("""{"A":null}""")]
    [InlineData("""{"A":[{"nested":[null]}]}""")]
    [InlineData("""{"A":[{"nested":[{"Password":"private-canary"}]}]}""")]
    [InlineData("""{"A":[{"X":"private-canary","x":2}]}""")]
    [InlineData("""{"A":"\u0000"}""")]
    [InlineData("""{"A":"\uD800"}""")]
    [InlineData("""{"A":"private-canary",}""")]
    [InlineData("""{"A":true} {"B":false}""")]
    [InlineData("""{"":1}""")]
    [InlineData("""{"A.B.":true}""")]
    [InlineData("""{"A..B":1}""")]
    [InlineData("""{"Bad/Key":1}""")]
    [InlineData("""{"A":{"private-canary key":1}}""")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("")]
    public void RejectsMalformedOrAmbiguousJson(string text) => Invalid(text, false);

    [Theory]
    [InlineData("A: 1\na: 2")]
    [InlineData("A:\n  Key: 1\na.KEY: 2")]
    [InlineData("A.Key: 1\nA: 2")]
    [InlineData("Key: private-canary\n---\nKey: other")]
    [InlineData("Value: &value private-canary")]
    [InlineData("Value: *value")]
    [InlineData("Value: &value [1,2]\nOther: *value")]
    [InlineData("&key Name: private-canary")]
    [InlineData("!custom { Key: test }")]
    [InlineData("Key: !!str private-canary")]
    [InlineData("Key: [!!int 4]")]
    [InlineData("<<: { Key: private-canary }")]
    [InlineData("Key: [ {name: other} ]")]
    [InlineData("Key: [[1,2]]")]
    [InlineData("Key: {}")]
    [InlineData("Key:")]
    [InlineData("Key: null")]
    [InlineData("Key: [other, ~]")]
    [InlineData("Key: NULL")]
    [InlineData("Key: Null")]
    [InlineData("true: unexpected")]
    [InlineData("Private key: private-canary")]
    [InlineData("Key: \"private-canary")]
    [InlineData("Key: ok\0Another: ignored")]
    [InlineData("- item")]
    [InlineData("# just a comment")]
    public void RejectsYamlFeaturesOutsideTheConfigurationSubset(string text) => Invalid(text, true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BoundsDocumentDepthLogicalKeysAndTotalValues(bool yaml)
    {
        static string Nested(int count) => string.Concat(Enumerable.Repeat("{\"A\": ", count)) + "1" + new string('}', count);
        static string ArrayOf(int count) => "{\"A\": [" + string.Join(',', Enumerable.Repeat("1", count)) + "]}";
        string Keys(int count)
        {
            var fields = Enumerable.Range(1, count).Select(i => $"\"Name{i}\": 1");
            return yaml ? string.Join('\n', fields) : "{" + string.Join(',', fields) + "}";
        }

        Assert.Single(Read(Nested(8), yaml));
        Invalid(Nested(9), yaml);
        Assert.Equal(1024, Read(Keys(1024), yaml).Count);
        Invalid(Keys(1025), yaml);
        Assert.Single(Read(ArrayOf(4094), yaml));
        Invalid(ArrayOf(4095), yaml);
        // The document, 1,023 settings with three levels each and one array.
        string Branches(int items) => "{" + string.Concat(Enumerable.Range(1, 1023).Select(i => $"\"Name{i}\": {{\"A\": {{\"B\": {{\"C\": 1}}}}}},")) + ArrayOf(items)[1..];
        Assert.Equal(1024, Read(Branches(2), yaml).Count);
        Invalid(Branches(3), yaml);
        Invalid("{\"A\": {\"" + new string('b', 159) + "\": 1}}", yaml);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnforcesByteLimitsOnShortReadsAndNeverEchoesInputOrIoErrors(bool yaml)
    {
        const int max = 256 * 1024;
        using var input = new Chunked(Encoding.UTF8.GetBytes("{}".PadRight(max)));
        Assert.Empty(StructuredLayer.Read(input, yaml));
        using var oversized = new Chunked(Encoding.UTF8.GetBytes("{}".PadRight(max + 10_000)));
        Failure(() => StructuredLayer.Read(oversized, yaml));
        Assert.Equal(max + 1, oversized.Total);
        using var malformed = new Chunked([123, 125, 255]);
        Failure(() => StructuredLayer.Read(malformed, yaml));
        using var unreadable = new Chunked([], fail: true);
        Failure(() => StructuredLayer.Read(unreadable, yaml));
    }

    private static Dictionary<string, string> Read(string text, bool yaml = false)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(text));
        return StructuredLayer.Read(input, yaml);
    }

    private static void Invalid(string text, bool yaml) => Failure(() => Read(text, yaml));

    private static void Failure(Action action)
    {
        var error = Assert.Throws<FormatException>(action);
        Assert.Null(error.InnerException);
        Assert.Equal("Invalid or unreadable configuration layer. Check the file format, keys and limits.", error.Message);
    }

    private sealed class Chunked(byte[] bytes, bool fail = false) : MemoryStream
    {
        internal int Total { get; private set; }
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (fail) throw new IOException("Cannot read /private-canary.json");
            int count = Math.Min(73, Math.Min(bytes.Length - Total, buffer.Length));
            bytes.AsSpan(Total, count).CopyTo(buffer);
            Total += count;
            return count;
        }
    }
}
