using Newtonsoft.Json.Linq;
using Xunit;
using static Super.Json.Activities.Tests.Workflow;

namespace Super.Json.Activities.Tests;

public sealed class CompareTests
{
    private static (bool AreEqual, string[] Differences) Compare(object expected, object actual,
        bool ignoreArrayOrder = false, params string[] ignoredPaths)
    {
        var result = Run(new CompareJson(), ("Expected", expected), ("Actual", actual),
            ("IgnoredPaths", ignoredPaths), ("IgnoreArrayOrder", ignoreArrayOrder));
        var differences = Assert.IsType<JsonDifference[]>(result["Differences"]);
        Assert.Equal(differences.Length == 0, result["AreEqual"]);
        return ((bool)result["AreEqual"], differences.Select(item => item.ToString()).ToArray());
    }

    private const string Before = """{"id":1,"updatedAt":"x","a/b":{"~":1},"lines":[{"sku":"A","updatedAt":1},{"sku":"B","updatedAt":2}],"old":null}""";
    private const string After = """{"new":[1],"updatedAt":"y","a/b":{"~":2},"lines":[{"sku":"A","updatedAt":3},{"sku":"C","updatedAt":2},{"sku":"D"}],"id":"1"}""";

    [Fact]
    public void ListsAddedRemovedAndChangedValuesInDocumentOrder()
    {
        var differences = JsonComparer.Compare(Before, After);
        Assert.Equal([
            ("/id", JsonDifferenceKind.Changed, "1", "\"1\""),
            ("/updatedAt", JsonDifferenceKind.Changed, "\"x\"", "\"y\""),
            ("/a~1b/~0", JsonDifferenceKind.Changed, "1", "2"),
            ("/lines/0/updatedAt", JsonDifferenceKind.Changed, "1", "3"),
            ("/lines/1/sku", JsonDifferenceKind.Changed, "\"B\"", "\"C\""),
            ("/lines/2", JsonDifferenceKind.Added, null, """{"sku":"D"}"""),
            // A member with the value null exists. It is not the same as a missing member.
            ("/old", JsonDifferenceKind.Removed, "null", null),
            ("/new", JsonDifferenceKind.Added, null, "[1]")
        ], differences.Select(item => (item.Pointer, item.Kind, item.Expected is { } left ? Text(left) : null,
            item.Actual is { } right ? Text(right) : null)));
        Assert.Equal("Changed /id", differences[0].ToString());
        Assert.Equal("Changed (document)", Assert.Single(JsonComparer.Compare("1", "2")).ToString());
        Assert.Equal(8, Compare(Parse(Before), After).Differences.Length);
    }

    [Fact]
    public void LeavesOutIgnoredPaths()
    {
        Assert.Equal(["Changed /id", "Changed /a~1b/~0", "Changed /lines/1/sku", "Added /lines/2", "Removed /old", "Added /new"],
            Compare(Before, After, ignoredPaths: "$..updatedAt").Differences);
        Assert.Equal((true, []), Compare(Before, After, false,
            "/id", "/updatedAt", "/a~1b/~0", "$.lines[*]", "/old", "/new", "/not/there"));
        Assert.Equal(["Changed /1/a"], Compare("""[{"a":1,"t":1},{"a":1,"t":1}]""", """[{"a":1},{"a":2,"t":2}]""", false, "$[*].t").Differences);
        Assert.True(Compare(Before, After, ignoredPaths: "$").AreEqual);
        // Ignoring a member of an added object does not hide the object.
        Assert.Equal(["Added /o"], Compare("{}", """{"o":{"t":1}}""", ignoredPaths: "$..t").Differences);
    }

    [Theory]
    // The ignored item takes no position.
    [InlineData("""[{"n":1},{"temp":1},{"n":2}]""", """[{"n":1},{"n":2}]""")]
    [InlineData("""[{"n":1},{"temp":1},{"n":2}]""", """[{"n":1},{"n":2},{"temp":2}]""")]
    [InlineData("""[{"n":1},{"temp":1},{"n":2}]""", """[{"n":1},{"n":3},{"temp":2}]""", "Changed /1/n")]
    [InlineData("""[{"temp":1},{"n":1},{"n":2}]""", """[{"n":1}]""", "Removed /2")]
    [InlineData("""[{"n":1}]""", """[{"temp":1},{"n":1},{"n":2}]""", "Added /2")]
    [InlineData("""[{"temp":1},[1,2]]""", """[[1,3]]""", "Changed /0/1")]
    // Only one of the two values is ignored.
    [InlineData("""{"x":{"temp":1}}""", """{"x":{"n":1}}""", "Added /x")]
    [InlineData("""{"x":{"n":1}}""", """{"x":{"temp":1}}""", "Removed /x")]
    [InlineData("""{"temp":1}""", """{"n":1}""", "Added (document)")]
    public void AnIgnoredValueNeverHidesAnother(string expected, string actual, params string[] differences) =>
        Assert.Equal(differences, Compare(expected, actual, ignoredPaths: "$..[?(@.temp)]").Differences);

    [Theory]
    [InlineData("updatedAt")]
    [InlineData("")]
    [InlineData("/a~2")]
    [InlineData("$[?")]
    public void RejectsAnIgnoredPathThatCannotMatch(string path) =>
        Assert.Throws<ArgumentException>(() => Compare("{}", "{}", ignoredPaths: path));

    [Fact]
    public void ToleratesAnotherArrayOrderAtEveryLevelButNotAnotherCount()
    {
        const string left = """{"a":[{"id":1,"tags":["x","y"]},{"id":2,"tags":[]},{"id":2,"tags":[]}]}""";
        const string right = """{"a":[{"tags":[],"id":2.0},{"tags":["y","x"],"id":1},{"id":2,"tags":[]}]}""";
        Assert.NotEmpty(Compare(left, right).Differences);
        Assert.True(Compare(left, right, ignoreArrayOrder: true).AreEqual);
        // Duplicates count. An item without a partner is reported as a whole.
        Assert.Equal(["Removed /1", "Removed /2", "Added /1"], Compare("[1,1,2]", "[1,3]", ignoreArrayOrder: true).Differences);
        Assert.True(Compare("""[{"id":1,"t":1},{"id":2,"t":2}]""", """[{"id":2,"t":9},{"id":1}]""", true, "$[*].t").AreEqual);
        Assert.True(Compare("[1,2,3]", "[3,1]", true, "/1").Differences is ["Removed /0"]);
    }

    [Theory]
    [InlineData("1", "1.0", true)]
    [InlineData("100", "1e2", true)]
    [InlineData("0", "-0.0", true)]
    [InlineData("0.1", "0.10", true)]
    // Both sides become 9007199254740992 as a double.
    [InlineData("9007199254740993", "9007199254740992.0", false)]
    [InlineData("123456789012345678901234567890", "123456789012345678901234567891", false)]
    [InlineData("1", "\"1\"", false)]
    [InlineData("0", "false", false)]
    [InlineData("null", "false", false)]
    [InlineData("\"\\u00e9\"", "\"é\"", true)]
    // Two spellings of the same letter are different JSON strings.
    [InlineData("\"e\\u0301\"", "\"é\"", false)]
    [InlineData("\"A\"", "\"a\"", false)]
    [InlineData("""{"a":1,"b":2}""", """{ "b": 2, "a": 1 }""", true)]
    [InlineData("""{"a":1}""", """{"A":1}""", false)]
    [InlineData("[]", "{}", false)]
    [InlineData("\"2026-12-01T08:00:00Z\"", "\"2026-12-01T08:00:00.000Z\"", false)]
    public void ComparesByMeaning(string left, string right, bool equal)
    {
        Assert.Equal(equal, Compare(left, right).AreEqual);
        Assert.Equal(equal, Compare($"[{right}]", $"[{left}]", ignoreArrayOrder: true).AreEqual);
    }

    [Fact]
    public void TreatsTheDotNetTypesOfTokensLikeTheirJsonText()
    {
        var token = new JObject
        {
            ["single"] = 0.1f, ["decimal"] = 0.10m, ["exact"] = 12345678901234567.89m, ["byte"] = (byte)1, ["max"] = ulong.MaxValue,
            ["date"] = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc), ["id"] = Guid.Empty,
            ["uri"] = new Uri("https://example.invalid/a"), ["span"] = TimeSpan.FromSeconds(1), ["bytes"] = new byte[] { 1 },
            ["letter"] = new JValue('A')
        };
        const string text = """
            {"single":0.1,"decimal":0.1,"exact":12345678901234567.89,"byte":1,"max":18446744073709551615,
             "date":"2026-12-01T08:00:00Z","id":"00000000-0000-0000-0000-000000000000",
             "uri":"https://example.invalid/a","span":"00:00:01","bytes":"AQ==","letter":"A"}
            """;
        // A decimal token keeps digits that JSON text loses when it becomes a double.
        Assert.Equal(["Changed /exact"], Compare(token, text).Differences);
        Assert.True(Compare(token, token.DeepClone()).AreEqual);
        // A double writes this number with an exponent and a decimal does not.
        Assert.True(Compare(new JArray(0.000030000000000000004m), "[3.0000000000000004E-05]").AreEqual);
        // Deserialize JSON converts date text to a date. Both forms are equal.
        Assert.True(Compare(JToken.Parse("""{"d":"2026-12-01T08:00:00Z"}"""), """{"d":"2026-12-01T08:00:00Z"}""").AreEqual);
    }

    [Fact]
    public void ToTokenKeepsTheDigitsThatADoubleLoses()
    {
        var token = JsonComparer.ToToken("""{"a":[9007199254740993.0,0.1,1e300,1E-30,1.0,12345678901234567890],"b":{"c":0.1234567890123456789012345678},"d":"2026-01-02T03:04:05Z"}""");
        Assert.Equal([9007199254740993.0m, 0.1, 1e300, 1e-30, 1.0], token["a"]!.Take(5).Select(item => ((JValue)item).Value));
        Assert.Equal(JTokenType.Integer, token["a"]![5]!.Type);
        Assert.Equal(0.1234567890123456789012345678m, ((JValue)token["b"]!["c"]!).Value);
        Assert.Equal("2026-01-02T03:04:05Z", ((JValue)token["d"]!).Value);
        Assert.Equal(0.1234567890123456789m, ((JValue)JsonComparer.ToToken(new Dictionary<string, object> { ["a"] = 0.1234567890123456789m })["a"]!).Value);
        // A Double is written with an exponent. Its text must stay the same Double.
        Assert.Equal(1e28, ((JValue)JsonComparer.ToToken("1E+28")).Value);
        Assert.Equal(1e28m, ((JValue)JsonComparer.ToToken("10000000000000000000000000000.0")).Value);
        Assert.Empty(JsonComparer.Compare(JsonComparer.ToToken("[10000000000000000000000000000]"), JsonComparer.ToToken("[10000000000000000000000000000.0]")));
    }

    [Fact]
    public void ReturnsCopiesAndHandlesLargeUnorderedArrays()
    {
        var actual = Parse("""{"a":{"b":1}}""");
        ((JObject)JsonComparer.Compare("{}", actual)[0].Actual!)["b"] = 2;
        Assert.Equal("""{"a":{"b":1}}""", Text(actual));

        // Comparing every pair would need 10 billion comparisons.
        var numbers = Enumerable.Range(0, 100_000).ToArray();
        Assert.Empty(JsonComparer.Compare(new JArray(numbers), new JArray(Enumerable.Reverse(numbers)), new() { IgnoreArrayOrder = true }));
    }
}
