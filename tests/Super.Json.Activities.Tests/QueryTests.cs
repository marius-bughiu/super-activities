using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;
using static Super.Json.Activities.Tests.Workflow;

namespace Super.Json.Activities.Tests;

public sealed class QueryTests
{
    private const string Orders = """
        {"orders":[
          {"id":"A17","open":true,"total":29.9,"due":"2026-12-01T08:00:00Z","lines":2},
          {"id":"A18","open":false,"total":12,"due":null,"lines":1},
          {"id":"A19","open":true,"total":4.5,"lines":3}
        ],"count":3,"odd name":{"a/b":"x"}}
        """;

    private static IDictionary<string, object> Query<T>(object document, string query,
        JsonQueryLanguage language = JsonQueryLanguage.JsonPath, bool throwOnMissing = false) =>
        Run(new QueryJson<T> { Language = language }, ("Document", document), ("Query", query), ("ThrowOnMissing", throwOnMissing));

    [Fact]
    public void ReturnsTheFirstMatchAndTheTypedListInBothLanguages()
    {
        foreach (var (language, query) in new[] {
            (JsonQueryLanguage.JsonPath, "$.orders[?(@.open == true)].id"), (JsonQueryLanguage.JmesPath, "orders[?open].id") })
        {
            foreach (var document in new object[] { Orders, Parse(Orders),
                new Dictionary<string, object> { ["orders"] = Parse(Orders)["orders"]! } })
            {
                var result = Query<string>(document, query, language);
                Assert.Equal("A17", result["Value"]);
                Assert.Equal(["A17", "A19"], Assert.IsType<string[]>(result["Values"]));
                Assert.Equal(true, result["Found"]);
            }
        }
    }

    [Theory]
    [InlineData("$.missing", JsonQueryLanguage.JsonPath)]
    [InlineData("$.orders[9].id", JsonQueryLanguage.JsonPath)]
    [InlineData("missing", JsonQueryLanguage.JmesPath)]
    [InlineData("orders[?total > `100`]", JsonQueryLanguage.JmesPath)]
    public void ReportsNoMatchOrRaisesAnError(string query, JsonQueryLanguage language)
    {
        var result = Query<int>(Orders, query, language);
        Assert.Equal(0, result["Value"]);
        Assert.Empty(Assert.IsType<int[]>(result["Values"]));
        Assert.Equal(false, result["Found"]);
        Assert.Contains("no match", Assert.Throws<InvalidOperationException>(
            () => Query<int>(Orders, query, language, throwOnMissing: true)).Message);
    }

    [Fact]
    public void ConvertsMatchesWithoutChangingTheirValue()
    {
        Assert.Equal(3, Query<int>(Orders, "$.count")["Value"]);
        Assert.Equal(12m, Query<decimal>(Orders, "$.orders[1].total")["Value"]);
        Assert.Equal(true, Query<bool>(Orders, "$.orders[0].open")["Value"]);
        // The offset stays. Json.NET's default conversion would return local time.
        var due = Assert.IsType<DateTime>(Query<DateTime>(Orders, "$.orders[0].due")["Value"]);
        Assert.Equal((new DateTime(2026, 12, 1, 8, 0, 0), DateTimeKind.Utc), (due, due.Kind));
        Assert.Null(Query<int?>("""{"a":null}""", "$.a")["Value"]);
        Assert.Equal(2, Query<int>("""{"a":2.0}""", "$.a")["Value"]);
        Assert.Equal(DayOfWeek.Friday, Query<DayOfWeek>("""{"a":"Friday"}""", "$.a")["Value"]);
        var order = Assert.IsType<Dictionary<string, object>>(Query<Dictionary<string, object>>(Orders, "$.orders[0]")["Value"]);
        Assert.Equal("2026-12-01T08:00:00Z", order["due"]);
    }

    [Fact]
    public void ReturnsTextForStringsAndJsonTextForEverythingElse()
    {
        Assert.Equal(["A17", "true", "29.9", "2026-12-01T08:00:00Z", "2"], Assert.IsType<string[]>(Query<string>(Orders, "$.orders[0].*")["Values"]));
        Assert.Equal("""{"a/b":"x"}""", Query<string>(Orders, "$['odd name']")["Value"]);
        // Deserialize JSON may already have turned the text into a date.
        var converted = JToken.Parse("""{"due":"2026-12-01T08:00:00Z"}""");
        Assert.Equal(JTokenType.Date, converted["due"]!.Type);
        Assert.Equal("2026-12-01T08:00:00Z", Query<string>(converted, "$.due")["Value"]);
    }

    [Theory]
    [InlineData("""{"a":12.5}""", "number")]
    [InlineData("""{"a":1e20}""", "number")]
    [InlineData("""{"a":true}""", "Boolean")]
    [InlineData("""{"a":null}""", "null")]
    [InlineData("""{"a":"secret-value"}""", "string")]
    [InlineData("""{"a":{"b":1}}""", "object")]
    [InlineData("""{"a":[1]}""", "array")]
    public void RefusesALossyConversionAndNamesOnlyTheJsonType(string document, string type)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Query<int>(document, "$.a"));
        Assert.Contains($"Match 1 is a JSON {type} that cannot be converted to System.Int32", error.Message);
        Assert.DoesNotContain("secret-value", error.ToString());
        Assert.Throws<InvalidOperationException>(() => Query<bool>("""{"a":2}""", "$.a"));
    }

    [Fact]
    public void ReturnsCopiesOfTokens()
    {
        var document = Parse(Orders);
        var match = Assert.IsType<JObject>(Query<JObject>(document, "$.orders[0]")["Value"]);
        match["id"] = "changed";
        Assert.Equal("A17", (string?)document["orders"]![0]!["id"]);
        var list = Query<JToken>(document, "orders", JsonQueryLanguage.JmesPath);
        Assert.Equal(3, Assert.IsType<JToken[]>(list["Values"]).Length);
        Assert.Equal(3, Assert.IsType<JArray>(Query<JArray>(document, "orders", JsonQueryLanguage.JmesPath)["Value"]).Count);
    }

    [Theory]
    [InlineData("sum(orders[*].lines)", "6")]
    [InlineData("max_by(orders, &total).id", "\"A17\"")]
    [InlineData("orders[?due == '2026-12-01T08:00:00Z'].id | [0]", "\"A17\"")]
    [InlineData("orders[-1].{key: id, size: lines}", """{"key":"A19","size":3}""")]
    public void SupportsJmesPathFunctionsAndDatesAsText(string query, string expected) =>
        Assert.Equal(expected, Text(Query<JToken>(Orders, query, JsonQueryLanguage.JmesPath)["Value"]));

    // The guide lists these differences from RFC 9535. A change of Json.NET must update it.
    [Theory]
    [InlineData("$[(@.length-1)]")]
    [InlineData("$[?@.a == 1]")]
    [InlineData("$[?(length(@.a) == 1)]")]
    [InlineData("$[?(!@.a)]")]
    [InlineData("$[-1]")]
    [InlineData("$[99999999999]")]
    [InlineData("$[::0]")]
    [InlineData("$[?(@.a =~ /(/)]")]
    [InlineData("a.b")]
    public void RejectsScriptsAndUnsupportedJsonPathSyntax(string query)
    {
        var error = Assert.Throws<ArgumentException>(() => Query<JToken>("""[{"a":"text"}]""", query));
        Assert.StartsWith("Query is not a valid JSONPath expression.", error.Message);
    }

    [Theory]
    [InlineData("orders[")]
    [InlineData("unknown(@)")]
    [InlineData("orders[::0]")]
    [InlineData("orders[?id == `{'a':1}`]")]
    public void RejectsJmesPathThatCannotWork(string query)
    {
        var error = Assert.Throws<ArgumentException>(() => Query<JToken>(Orders, query, JsonQueryLanguage.JmesPath));
        Assert.StartsWith("Query is not a valid JMESPath expression.", error.Message);
    }

    // The guide describes how the number in the filter decides the conversion of text.
    [Theory]
    [InlineData("12.5", "$[?(@.a > 10.0)]", true)]
    [InlineData("12,5", "$[?(@.a > 100.0)]", true)]
    [InlineData("12", "$[?(@.a > 10)]", true)]
    [InlineData("12.5", "$[?(@.a > 10)]", null)]
    [InlineData("text", "$[?(@.a > 10.0)]", null)]
    public void ComparesTextWithANumberAsTheGuideSays(string text, string query, bool? found)
    {
        var document = new JArray(new JObject { ["a"] = text });
        if (found is { } expected) Assert.Equal(expected, Query<JToken>(document, query)["Found"]);
        else Assert.Contains("cannot be converted", Assert.Throws<InvalidOperationException>(() => Query<JToken>(document, query)).Message);
    }

    [Fact]
    public void KeepsDocumentValuesOutOfErrors()
    {
        const string mixed = """[{"a":1},{"a":"secret-value"}]""";
        var comparison = Assert.Throws<InvalidOperationException>(() => Query<JToken>(mixed, "$[?(@.a > 0)]"));
        Assert.DoesNotContain("secret-value", comparison.ToString());
        Assert.Equal(1, Query<int>(mixed, "[?a > `0`].a", JsonQueryLanguage.JmesPath)["Value"]);

        var error = Assert.Throws<InvalidOperationException>(() =>
            Query<JToken>("""[{"a":{"b":"secret-value"}}]""", "sort_by(@, &a)", JsonQueryLanguage.JmesPath));
        Assert.Contains("the expression returned object", error.Message);
        Assert.DoesNotContain("secret-value", error.ToString());
    }

    [Fact]
    public void StopsARegularExpressionThatBacktracksAndLimitsExpressions()
    {
        var hostile = new JArray(new JObject { ["a"] = new string('a', 60) + "!" });
        var slow = Assert.Throws<InvalidOperationException>(() => Query<JToken>(hostile, "$[?(@.a =~ /^(a+)+$/)]"));
        Assert.Contains("250 ms", slow.Message);

        foreach (var language in Enum.GetValues<JsonQueryLanguage>())
        {
            Assert.Contains("4096", Assert.Throws<ArgumentException>(() => Query<JToken>("[]", "$" + new string('.', 4096), language)).Message);
            Assert.Throws<ArgumentException>(() => Query<JToken>("[]", " ", language));
        }
        // Json.NET must read the longest nested expression on a small stack.
        Exception? error = null;
        var worker = new Thread(() => error = Record.Exception(() =>
        {
            foreach (var start in new[] { "[?(@", "[ ?(@" })
            {
                string Nest(int count) => "$" + string.Concat(Enumerable.Repeat(start, count)) + ".a" + string.Concat(Enumerable.Repeat(")]", count));
                Assert.Empty(JsonQuery.JsonPath(Parse("[1]"), Nest(64)));
                Assert.Contains("64 filters", Assert.Throws<ArgumentException>(() => JsonQuery.JsonPath(Parse("[1]"), Nest(65))).Message);
            }
        }), 256 * 1024);
        worker.Start();
        worker.Join();
        Assert.Null(error);
    }

    [Fact]
    public void CountsFiltersAndNotQuestionMarks()
    {
        var marks = new string('?', 65);
        Assert.Equal(true, Query<JToken>(new JArray(marks), $"$[?(@ == '{marks}')]")["Found"]);
        var optional = string.Concat(Enumerable.Repeat("(?:x)?", 40));
        Assert.Equal(true, Query<JToken>("""["xx"]""", $"$[?(@ =~ /^{optional}$/)]")["Found"]);
    }

    [Fact]
    public void LimitsTheNumberOfMatches()
    {
        var wide = new JArray(Enumerable.Range(0, 1100).Select(_ => new JArray(Enumerable.Repeat(1, 1000))));
        Assert.Contains("1000000 matches", Assert.Throws<InvalidOperationException>(() => JsonQuery.JsonPath(wide, "$[*][*]")).Message);
    }
}
