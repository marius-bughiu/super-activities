using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;
using static Super.Json.Activities.Tests.Workflow;

namespace Super.Json.Activities.Tests;

public sealed class JmesPathTests
{
    private static string Query(object document, string query, JsonQueryLanguage language = JsonQueryLanguage.JmesPath) =>
        Text(new JArray(Assert.IsType<JToken[]>(Run(new QueryJson<JToken> { Language = language },
            ("Document", document), ("Query", query))["Values"]).Cast<object>().ToArray()));

    private static string Evaluate(string document, string query) => Text(JsonQuery.JmesPath(Parse(document), query));

    // See JmesPathSuite/README.md for the source and the license.
    [Fact]
    public void PassesThePublicTestSuite()
    {
        var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "JmesPathSuite"), "*.json").OrderBy(Path.GetFileName, StringComparer.Ordinal)
            // Git may check the text out with Windows line breaks.
            .Select(file => (Name: Path.GetFileName(file), Text: File.ReadAllText(file).Replace("\r\n", "\n"))).ToList();
        Assert.Equal("FC338FEEB39D4B8818F3CFFC995B678FFE34AD114C53200CDCBFCDD98D38E0E7",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(files.Select(file => file.Text))))));

        var (cases, failures) = (0, new List<string>());
        foreach (var (name, text) in files)
        {
            foreach (var group in Parse(text))
            {
                foreach (var test in group["cases"]!)
                {
                    cases++;
                    var expression = (string)test["expression"]!;
                    JToken? result = null;
                    var error = Record.Exception(() => result = JsonQuery.JmesPath(group["given"]!, expression));
                    // Benchmarks have no expected result.
                    var passed = test["error"] is not null ? error is ArgumentException or InvalidOperationException
                        : error is null && (test["result"] is not { } expected || JsonComparer.AreEqual(expected, result!));
                    if (!passed) failures.Add($"{name}: {expression} returned {error?.Message ?? Text(result)} instead of {test["result"] ?? test["error"]}");
                }
            }
        }
        Assert.Empty(failures);
        Assert.Equal(908, cases);
    }

    [Theory]
    [InlineData("[?a == `29`].id", "[1,2,3]")]
    [InlineData("[?a == `29.0`].id", "[1,2,3]")]
    [InlineData("[?a != `29`].id", "[4]")]
    [InlineData("[?`{\"a\":2.9e1}` == {a: a}].id", "[1,2,3]")]
    [InlineData("contains([*].a, `29.0`)", "[true]")]
    [InlineData("contains([*].a, `28`)", "[false]")]
    [InlineData("max([0:2].a) == `29`", "[true]")]
    [InlineData("[?a == '29'].id", "[]")]
    public void ComparesNumbersByValue(string query, string expected)
    {
        const string text = """[{"id":1,"a":29},{"id":2,"a":29.0},{"id":3,"a":2.9e1},{"id":4,"a":29.5}]""";
        Assert.Equal(expected, Query(text, query));
        var tokens = new JArray(new object[] { 29, 29d, 29m, 29.5f }.Select((value, i) => new JObject { ["id"] = i + 1, ["a"] = new JValue(value) }));
        Assert.Equal(expected, Query(tokens, query));
    }

    [Theory]
    [InlineData("[?@ == `9007199254740993`]", "[9007199254740993]")]
    [InlineData("[?@ > `9007199254740992`]", "[9007199254740993,12345678901234567891,12345678901234567890]")]
    [InlineData("[?@ >= `12345678901234567890`]", "[12345678901234567891,12345678901234567890]")]
    [InlineData("sort(@)", "[9007199254740992,9007199254740993,12345678901234567890,12345678901234567891]")]
    [InlineData("max(@)", "12345678901234567891")]
    [InlineData("sum(@)", "24709372200978617766")]
    [InlineData("avg([[1], [1]][])", "9007199254740993")]
    [InlineData("avg(@[0:2])", "9007199254740992.5")]
    [InlineData("avg(@[2:4])", "12345678901234567890.5")]
    [InlineData("sum([[1], `0.5`])", "9007199254740993.5")]
    public void KeepsAllDigitsOfLargeIntegers(string query, string expected) =>
        Assert.Equal(expected, Evaluate("[9007199254740992,9007199254740993,12345678901234567891,12345678901234567890]", query));

    [Theory]
    [InlineData("abs(@)", "-9223372036854775808", "9223372036854775808")]
    [InlineData("abs(@)", "-12345678901234567890", "12345678901234567890")]
    [InlineData("abs(@)", "-2.5", "2.5")]
    [InlineData("sum(@)", "[0.1,0.2]", "0.3")]
    [InlineData("sum(@)", "[29.9,12,4.5]", "46.4")]
    [InlineData("sum(@)", "[0.5,0.5]", "1")]
    [InlineData("sum(@)", "[1e300,1e300]", "2E+300")]
    [InlineData("sum(@)", "[1e-30,1e-30]", "2E-30")]
    [InlineData("sum(@)", "[79228162514264337593543950335,0.5]", "7.922816251426434E+28")]
    [InlineData("avg(@)", "[1,2]", "1.5")]
    [InlineData("avg(@)", "[1,3]", "2")]
    [InlineData("avg(@)", "[10,0,0]", "3.3333333333333335")]
    [InlineData("avg(@)", "[1.7e308,1.7e308]", "1.7E+308")]
    [InlineData("sum(@)", "[1.7e308,1.7e308,-1.7e308]", "1.7E+308")]
    [InlineData("avg(@)", "[]", "null")]
    [InlineData("[ceil(@), floor(@)]", "-1.5", "[-1,-2]")]
    [InlineData("[ceil(@), floor(@)]", "7", "[7,7]")]
    [InlineData("ceil(@)", "1e300", "1E+300")]
    [InlineData("sort(@)", "[12,4.5,4.4]", "[4.4,4.5,12]")]
    [InlineData("sort(@)", "[4500012345,2]", "[2,4500012345]")]
    [InlineData("sort_by(@, &[0])[]", "[[1],[0.9],[0.6]]", "[0.6,0.9,1]")]
    public void CalculatesWithoutSurprisingRounding(string query, string document, string expected) =>
        Assert.Equal(expected, Evaluate(document, query));

    [Theory]
    [InlineData("abs(@)", "-2.50", "2.50")]
    [InlineData("ceil(@)", "2.5", "3")]
    [InlineData("floor(@)", "-2.5", "-3")]
    [InlineData("sum([@, @])", "0.1", "0.2")]
    [InlineData("sum([@, @])", "2.50", "5")]
    [InlineData("avg([@, @])", "12345678901234567.89", "12345678901234567.89")]
    [InlineData("sum([@, `0.01`])", "12345678901234567.89", "12345678901234567.90")]
    [InlineData("[@] == `[12.5]`", "12.50", "true")]
    [InlineData("@ > `12.4`", "12.5", "true")]
    public void ReadsDecimalTokens(string query, string value, string expected) =>
        Assert.Equal(expected, Text(JsonQuery.JmesPath(new JValue(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture)), query)));

    [Theory]
    [InlineData("max(@[0:2])", "1.0000000000000000000000000001")]
    [InlineData("[0] < [1]", "true")]
    [InlineData("[1] <= [0]", "false")]
    [InlineData("[?@ > `1`]", "[1.0000000000000000000000000001,2.5,2.5000000000000000000000000001,2.5,1000000000000000000000000000000]")]
    [InlineData("[?@ == `2.5`]", "[2.5,2.5]")]
    [InlineData("[?@ < `0`]", "[-1E-30]")]
    // Equal numbers keep their order.
    [InlineData("sort(@)", "[-1E-30,0.0000000000000000000000000001,1.0,1.0000000000000000000000000001,2.5,2.5,2.5000000000000000000000000001,1000000000000000000000000000000]")]
    public void ComparesDecimalTokensWithAllDigits(string query, string expected)
    {
        var document = new JArray(1.0m, 1.0000000000000000000000000001m, 2.5, 2.5000000000000000000000000001m, 2.5m,
            new JValue((object)System.Numerics.BigInteger.Pow(10, 30)), -1e-30, 0.0000000000000000000000000001m);
        Assert.Equal(expected, Text(JsonQuery.JmesPath(document, query)));
    }

    [Theory]
    [InlineData("[0:999999999999]", "[1,2,3]")]
    [InlineData("[-99999999999999999999:2]", "[1,2]")]
    [InlineData("[99999999999999999999::-1]", "[3,2,1]")]
    [InlineData("[::99999999999999999999]", "[1]")]
    [InlineData("[::-99999999999999999999]", "[3]")]
    [InlineData("[99999999999999999999]", "null")]
    [InlineData("[-99999999999999999999]", "null")]
    [InlineData("[-3]", "1")]
    [InlineData("[-4]", "null")]
    [InlineData("a[0:1]", "null")]
    public void AcceptsAnyPositionInAnIndexOrSlice(string query, string expected) =>
        Assert.Equal(expected, Evaluate("[1,2,3]", query));

    [Theory]
    [InlineData("*", """{"a":null,"b":1}""", "[1]")]
    [InlineData("length(*)", """{"a":null,"b":1}""", "1")]
    [InlineData("*.type(@)", """{"a":null,"b":1}""", """["null","number"]""")]
    [InlineData("[*][0]", "[[null],[1]]", "[1]")]
    [InlineData("[*].a", """[{"a":null},{"a":1},{}]""", "[1]")]
    [InlineData("[]", "[[null,1],null,[[2]]]", "[1,[2]]")]
    [InlineData("map(&a, @)", """[{"a":null},{"a":1}]""", "[null,1]")]
    [InlineData("[*].[a]", """[{"a":null},{"a":1}]""", "[[null],[1]]")]
    [InlineData("to_array(@)", "null", "[null]")]
    [InlineData("to_string(@)", "null", "\"null\"")]
    [InlineData("not_null(a, b, c)", """{"b":0,"c":1}""", "0")]
    [InlineData("a == b", """{"a":null}""", "true")]
    [InlineData("a == b", """{"a":[]}""", "false")]
    public void LeavesNullOutOfProjectionsOnly(string query, string document, string expected) =>
        Assert.Equal(expected, Evaluate(document, query));

    // The reference implementation reads !a.b as (!a).b, a.*.b.c as (a.*.b).c and a[*].{b: b}.b as (a[*].{b: b}).b.
    // A name finds nothing there, and a function gets the whole list.
    [Theory]
    [InlineData("list[?!a.b].n", """{"list":[{"n":1,"a":{"b":true}},{"n":2,"a":{"b":false}},{"n":3}]}""", "[2,3]")]
    [InlineData("!a.b == c", """{"a":{"b":true},"c":false}""", "true")]
    [InlineData("a.*.b.c", """{"a":{"x":{"b":{"c":1}},"y":{"b":{"c":2}}}}""", "[1,2]")]
    [InlineData("a[*].{id: id, total: sum(b[*].c)}.total", """{"a":[{"b":[{"c":1},{"c":2}]},{"b":[{"c":5}]}]}""", "[3,5]")]
    [InlineData("[?a].{x: a}.x", """[{"a":1},{"b":2},{"a":3}]""", "[1,3]")]
    [InlineData("[].{x: a}.x", """[[{"a":1}],{"a":2}]""", "[1,2]")]
    [InlineData("[1:].{x: a}.x", """[{"a":1},{"a":2}]""", "[2]")]
    [InlineData("*.{x: a}.x", """{"b":{"a":1},"c":{"a":2}}""", "[1,2]")]
    [InlineData("[*].{x: a}.{y: x[1]}.y", """[{"a":[1,2]},{"a":[3]}]""", "[2]")]
    [InlineData("[*].{x: a}.x[0]", """[{"a":[1,2]},{"a":[3]}]""", "[1,3]")]
    [InlineData("[*].[a, b].length(@)", """[{"a":1},{"a":2},{"a":3}]""", "[2,2,2]")]
    public void AppliesOperatorsToTheWholePath(string query, string document, string expected) =>
        Assert.Equal(expected, Evaluate(document, query));

    // The reference implementation gives the same results.
    [Theory]
    [InlineData("[?open][0]", "[]")]
    [InlineData("[?open] | [0].customer.name", "\"A\"")]
    [InlineData("[0:2][0]", "[]")]
    [InlineData("[*].lines[].sku", """["X","Y","X","Y"]""")]
    [InlineData("[?open][?customer.country == 'DE'].customer.name", "[]")]
    [InlineData("[?open] | [?customer.country == 'DE'].customer.name", """["B"]""")]
    [InlineData("[?open && customer.country == 'DE'].customer.name", """["B"]""")]
    [InlineData("[?open].customer[?country == 'DE'].name", """["B"]""")]
    [InlineData("[*].customer[?country == 'DE'].name", "[]")]
    [InlineData("[?open].lines[?sku == 'X'].sku", "[]")]
    [InlineData("[*].lines[?sku == 'X'].sku", """[["X"],["X"],[]]""")]
    [InlineData("[?open].lines[] | [?sku == 'X'].sku", """["X"]""")]
    [InlineData("[?open].lines[0].sku", """["X","Y"]""")]
    [InlineData("[].lines[0:1].sku", """[["X"],["X"],["Y"]]""")]
    [InlineData("[*].{n: customer.name, count: length(lines)}[?count > `1`].n", """["A"]""")]
    [InlineData("[?open].{n: customer.name}[-1]", """{"n":"B"}""")]
    [InlineData("[*].[customer.name, open][0]", """["A",true]""")]
    [InlineData("[*].customer.[name, country][0]", """["A","C","B"]""")]
    public void AppliesALaterStepToTheItemOrToTheList(string query, string expected) => Assert.Equal(expected, Evaluate("""
        [{"open":true,"customer":{"name":"A","country":"AT"},"lines":[{"sku":"X"},{"sku":"Y"}]},
         {"open":false,"customer":{"name":"C","country":"DE"},"lines":[{"sku":"X"}]},
         {"open":true,"customer":{"name":"B","country":"DE"},"lines":[{"sku":"Y"}]}]
        """, query));

    [Theory]
    [InlineData("a == b == c", """{"a":1,"b":1,"c":true}""", "true")]
    [InlineData("a || b && c", """{"b":1,"c":0}""", "0")]
    [InlineData("a && b || c", """{"a":[],"b":1,"c":""}""", "\"\"")]
    [InlineData("a && b", """{"a":[],"b":1}""", "[]")]
    [InlineData("(a || b).c", """{"b":{"c":1}}""", "1")]
    [InlineData("a | b || c | @", """{"a":{"c":1}}""", "1")]
    [InlineData("{a: a, a: b}", """{"a":1,"b":2}""", """{"a":2}""")]
    [InlineData("merge(@, {b: `2`, c: a})", """{"a":1,"b":1}""", """{"a":1,"b":2,"c":1}""")]
    [InlineData("merge()", "1", "{}")]
    [InlineData("[a, `[1]`] == [`[1]`, a]", """{"a":[1]}""", "true")]
    [InlineData("contains(@, `{\"a\":1}`)", """[{"a":1.0}]""", "true")]
    [InlineData("contains(@, `1`)", "\"1\"", "false")]
    [InlineData("contains(@, `null`)", "[1,null]", "true")]
    [InlineData("contains(@, a)", "[1,2]", "false")]
    [InlineData("contains([[*].a, b], [*].a)", """[{"a":1},{"a":2}]""", "true")]
    [InlineData("to_string([a, {b: a}])", """{"a":"é"}""", "\"[\\\"é\\\",{\\\"b\\\":\\\"é\\\"}]\"")]
    [InlineData("to_number('12.5')", "0", "12.5")]
    [InlineData("to_number('12,5')", "0", "null")]
    [InlineData("to_number(' 1')", "0", "null")]
    [InlineData("to_number('1e400')", "0", "null")]
    [InlineData("to_number(`true`)", "0", "null")]
    [InlineData("max_by(@, &a).n", """[{"n":1,"a":2},{"n":2,"a":2},{"n":3,"a":1}]""", "1")]
    [InlineData("min_by(@, &a)", "[]", "null")]
    [InlineData("sort_by(@, &a)[*].n", """[{"n":1,"a":"b"},{"n":2,"a":"a"},{"n":3,"a":"b"}]""", "[2,1,3]")]
    public void EvaluatesOperatorsAndFunctions(string query, string document, string expected) =>
        Assert.Equal(expected, Evaluate(document, query));

    [Fact]
    public void CountsAndSortsTextByCodePoint()
    {
        Assert.Equal("[2,\"b😀\"]", Evaluate("\"😀b\"", "[length(@), reverse(@)]"));
        // U+FF5E comes before U+1F600, whose surrogates start with U+D83D.
        Assert.Equal("[\"a\",\"ab\",\"～\",\"😀\"]", Evaluate("[\"😀\",\"～\",\"ab\",\"a\"]", "sort(@)"));
    }

    [Theory]
    [InlineData("o[?d == '2026-01-01T00:00:00Z'].n", "[1]")]
    [InlineData("o[?d == `\"2026-01-01T00:00:00Z\"`].n", "[1]")]
    [InlineData("o[?d > '2026-01-15'].n", "[2]")]
    [InlineData("o[?d > n].n", "[]")]
    [InlineData("o[?starts_with(d, '2026-01')].n", "[1]")]
    [InlineData("o[?contains(d, '2026-01')].n", "[1]")]
    [InlineData("join(',', o[*].d)", "[\"2026-02-01T00:00:00Z,2026-01-01T00:00:00Z\"]")]
    [InlineData("sort(o[*].d)", "[\"2026-01-01T00:00:00Z\",\"2026-02-01T00:00:00Z\"]")]
    [InlineData("max(o[*].d)", "[\"2026-02-01T00:00:00Z\"]")]
    [InlineData("max_by(o, &d).n", "[2]")]
    [InlineData("sort_by(o, &d)[-1].n", "[2]")]
    [InlineData("length(o[0].d)", "[20]")]
    [InlineData("$.o[?(@.d == '2026-01-01T00:00:00Z')].n", "[1]")]
    [InlineData("$.o[?(@.d =~ /^2026-01/)].n", "[1]")]
    [InlineData("$.o[1].d", "[\"2026-01-01T00:00:00Z\"]")]
    public void ReadsConvertedDatesAsText(string query, string expected)
    {
        const string text = """{"o":[{"n":2,"d":"2026-02-01T00:00:00Z"},{"n":1,"d":"2026-01-01T00:00:00Z"}]}""";
        var converted = JsonConvert.DeserializeObject<JObject>(text)!;
        var language = query[0] == '$' ? JsonQueryLanguage.JsonPath : JsonQueryLanguage.JmesPath;
        Assert.Equal(expected, Query(text, query, language));
        Assert.Equal(expected, Query(converted, query, language));
        Assert.Equal(JTokenType.Date, converted["o"]![0]!["d"]!.Type);
    }

    [Fact]
    public void ReadsOtherNetValuesAsJsonStoresThem()
    {
        var id = Guid.NewGuid();
        var document = new JObject
        {
            ["id"] = id, ["uri"] = new Uri("https://example.test/a"), ["time"] = TimeSpan.FromMinutes(90),
            ["bytes"] = new byte[] { 1, 2 }, ["letter"] = new JValue('A'), ["none"] = (string?)null
        };
        Assert.Equal($"""["{id}|https://example.test/a|01:30:00|AQI=|A"]""", Query(document, "join('|', [id, uri, time, bytes, letter])"));
        Assert.Equal("[true]", Query(document, "letter == 'A'"));
        Assert.Equal("[\"empty\"]", Query(document, "none || 'empty'"));
        Assert.Equal("[]", Query(document, "none"));
        Assert.Equal("[null]", Query(new JArray(document), "$[?(@.none == null)].none", JsonQueryLanguage.JsonPath));
        Assert.Equal("[\"2026-01-01T00:00:00Z\"]", Query(new JValue(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)), "@"));
    }

    [Theory]
    [InlineData("a b", "b is not expected at position 3.")]
    [InlineData("a.", "The expression ends too early.")]
    [InlineData("a = b", "= is not expected at position 3.")]
    [InlineData("a - b", "- is not expected at position 3.")]
    [InlineData("a[b]", "b is not expected at position 3.")]
    [InlineData("a[ ]", "] is not expected at position 4.")]
    [InlineData("'text", "The ' at position 1 has no closing '.")]
    [InlineData("a == `text`", "Write plain text in single quotes.")]
    [InlineData("\"\\x\"", "The name in double quotes at position 1 is not a valid JSON string.")]
    [InlineData("a.'a very long text that nobody wants to read'", "'a very long text th... is not expected at position 3.")]
    [InlineData("lenght(a)", "There is no function lenght.")]
    [InlineData("length()", "length needs 1 argument.")]
    [InlineData("join('x')", "join needs 2 arguments.")]
    [InlineData("not_null()", "not_null needs at least 1 argument.")]
    [InlineData("sort_by(a, b)", "Argument 2 of sort_by must start with &.")]
    [InlineData("length(&a)", "Argument 1 of length must not start with &.")]
    [InlineData("&a", "& is not expected at position 1.")]
    [InlineData("a[::0]", "The step of a slice cannot be 0.")]
    public void ExplainsAMistakeInTheExpression(string query, string message)
    {
        // The branch would never run, but the mistake is found anyway.
        foreach (var expression in new[] { query, $"a[?`false`] | {query}" })
        {
            var error = Assert.Throws<ArgumentException>(() => JsonQuery.JmesPath(Parse("[]"), expression));
            Assert.StartsWith("Query is not a valid JMESPath expression. ", error.Message);
        }
        Assert.EndsWith(message, Assert.Throws<ArgumentException>(() => JsonQuery.JmesPath(Parse("[]"), query)).Message);
    }

    [Theory]
    [InlineData("sum(@)", "sum needs an array of numbers as argument 1. It received an array with other items.")]
    [InlineData("sort(@)", "sort needs an array of numbers or an array of strings as argument 1. It received an array with other items.")]
    [InlineData("length(a)", "length needs a string, an array or an object as argument 1. It received null.")]
    [InlineData("starts_with('a', `1`)", "starts_with needs a string as argument 2. It received number.")]
    [InlineData("sort_by(@, &@)", "sort_by needs a number for every item or a string for every item. For one item, the expression returned string.")]
    [InlineData("max_by(@, &a)", "max_by needs a number for every item or a string for every item. For one item, the expression returned null.")]
    [InlineData("sum(`[1e308,1e308]`)", "The total is outside the range of a double.")]
    [InlineData("sum(`[1e308,1e308]`) > `1`", "The total is outside the range of a double.")]
    [InlineData("sum(`[1e308,1e308]`) == `1`", "The total is outside the range of a double.")]
    [InlineData("sort([sum(`[-1e308,-1e308]`), `1`])", "The total is outside the range of a double.")]
    [InlineData("to_string(sum(`[1e308,1e308]`))", "The total is outside the range of a double.")]
    public void ExplainsADocumentThatDoesNotFit(string query, string message) =>
        Assert.Equal($"The JMESPath expression cannot be applied to this document. {message}",
            Assert.Throws<InvalidOperationException>(() => Evaluate("""[1,"SECRET"]""", query)).Message);

    [Theory]
    [InlineData("@")]
    [InlineData("{all: @, first: a}")]
    [InlineData("[@, a]")]
    public void NeverAttachesTheDocumentToAResult(string query)
    {
        var document = new JObject { ["a"] = new JArray(1) };
        Query(document, query);
        Assert.Null(document.Parent);
        Assert.Equal("""{"a":[1]}""", Text(document));
    }

    // A document can put text where a function expects a number.
    [Fact]
    public void NoFunctionRepeatsAValueInAnError()
    {
        var failures = 0;
        foreach (var name in JmesPathEngine.FunctionNames)
        {
            foreach (var first in new[] { "s", "n", "list", "map", "&s" })
            {
                foreach (var rest in new[] { "", ", s", ", n", ", &s", ", &map", ", &n", ", list", ", map" })
                {
                    try { Query("""{"s":"SECRET","n":-7654321.5,"list":[{"s":"SECRET","map":{"x":"SECRET"}},{"s":1}],"map":{"x":"SECRET"}}""", $"{name}({first}{rest})"); }
                    catch (Exception error) when (error is InvalidOperationException or ArgumentException)
                    {
                        failures++;
                        Assert.DoesNotContain("SECRET", error.ToString());
                        Assert.DoesNotContain("7654321", error.ToString());
                    }
                }
            }
        }
        Assert.InRange(failures, 100, int.MaxValue);
    }

    [Fact]
    public void LimitsTheResult()
    {
        var deep = string.Join("|", Enumerable.Repeat("[@]", JsonInput.MaxDepth + 1));
        Assert.Contains("64 levels", Assert.Throws<InvalidOperationException>(() => Evaluate("1", deep)).Message);
        Assert.Equal(JsonInput.MaxDepth, Evaluate("1", deep[4..]).Count(c => c == '['));
    }

    // Every step doubles a list or a text. A small result at the end does not hide it.
    [Theory]
    [InlineData("[1,1]", 40, "[@,@][]", "@", "10000000 values")]
    [InlineData("[1,1]", 21, "[@,@][]", "[*].[@,@,@] | length(@)", "10000000 values")]
    [InlineData("\"x\"", 40, "join('',[@,@])", "length(@)", "100000000 characters of text")]
    public void LimitsWhatAnExpressionCreates(string document, int count, string step, string end, string limit)
    {
        var expression = string.Concat(Enumerable.Repeat($"{step} | ", count)) + end;
        Assert.EndsWith($"creates more than {limit}.", Assert.Throws<InvalidOperationException>(() => Evaluate(document, expression)).Message);
    }

    // The number is the smallest limit that is enough. Each step counts its items or the entries that it creates.
    [Theory]
    [InlineData("length(list[*])", 3)]
    [InlineData("length(list[*] | [*])", 6)]
    [InlineData("length(lists[*][*])", 5)]
    [InlineData("length(list[?`false`])", 3)]
    [InlineData("length(list[1:])", 2)]
    [InlineData("length(lists[])", 3)]
    [InlineData("length(map.*)", 2)]
    [InlineData("length([map, map, map])", 3)]
    [InlineData("length({a: map, b: map})", 2)]
    [InlineData("length(map(&a, list))", 3)]
    [InlineData("length(sort_by(list, &@))", 3)]
    [InlineData("max_by(list, &@)", 3)]
    [InlineData("min_by(list, &@)", 3)]
    [InlineData("length(sort(list))", 3)]
    [InlineData("length(reverse(list))", 3)]
    [InlineData("length(keys(map))", 2)]
    [InlineData("length(values(map))", 2)]
    [InlineData("length(merge(map, {c: map}))", 4)]
    [InlineData("length([to_array(map), to_array(map)])", 4)]
    [InlineData("to_string([list])", 6)]
    [InlineData("[list] == [list]", 12)]
    // The result has a limit of its own. A part of the document counts too, because the activity copies it.
    [InlineData("map", 3)]
    [InlineData("@", 14)]
    [InlineData("[list, map]", 8)]
    [InlineData("{a: list, b: map}", 8)]
    public void CountsTheValuesOfEveryStep(string expression, int needed)
    {
        var query = JmesPathEngine.Parse(expression, needed);
        query(Numbers);
        // The next evaluation starts at zero.
        query(Numbers);
        var error = Assert.Throws<FormatException>(() => JmesPathEngine.Parse(expression, needed - 1)(Numbers));
        Assert.Equal($"The expression processes or creates more than {needed - 1} values.", error.Message);
    }

    [Theory]
    // A separator counts for each text.
    [InlineData("join('-', ['a', 'bc'])", 5)]
    [InlineData("reverse('abc')", 3)]
    [InlineData("to_string(list)", 7)]
    [InlineData("to_string(`1`)", 1)]
    [InlineData("[to_string(list), reverse('abc')]", 10)]
    public void CountsTheTextOfEveryStep(string expression, int needed)
    {
        JmesPathEngine.Parse(expression, maxText: needed)(Numbers);
        var error = Assert.Throws<FormatException>(() => JmesPathEngine.Parse(expression, maxText: needed - 1)(Numbers));
        Assert.Equal($"The expression creates more than {needed - 1} characters of text.", error.Message);
    }

    private static JToken Numbers => Parse("""{"list":[3,1,2],"lists":[[1,2],[3]],"map":{"a":1,"b":2}}""");

    [Fact]
    public void StopsBeforeALargeListOrTextExists()
    {
        // Without a limit, one step creates a list of a million entries or a text of ten million characters.
        var thousand = "[" + string.Join(",", Enumerable.Repeat("@", 1000)) + "]";
        var (list, text) = (new JArray(Enumerable.Range(0, 1000)), new JValue(new string('x', 10_000)));
        foreach (var (expression, document) in new (string, JToken)[]
        {
            ($"{thousand}[]", list),
            ($"join('', {thousand})", text),
            ($"to_string({thousand})", text)
        })
        {
            var query = JmesPathEngine.Parse(expression, maxItems: 10_000, maxText: 100_000);
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Throws<FormatException>(() => query(document));
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 2_000_000);
        }
    }

    [Fact]
    public void ReadsANewListInContainsOnce()
    {
        var document = new JObject
        {
            ["groups"] = new JArray(Enumerable.Range(0, 2000).Select(i => new JArray(i))),
            ["users"] = new JArray(Enumerable.Range(0, 2000).Select(i => new JObject { ["id"] = i }))
        };
        // A copy for every group would create four million values.
        Assert.False((bool)JmesPathEngine.Parse("contains(groups, users[*].id)", maxItems: 10_000)(document));
    }

    // Robot and test hosts run workflows on threads with 1 MB or less.
    [Fact]
    public void LongExpressionsFitOnASmallStack()
    {
        Exception? error = null;
        var worker = new Thread(() => error = Record.Exception(() =>
        {
            string Nest(string open, string close, int count) => string.Concat(Enumerable.Repeat(open, count)) + "@" + string.Concat(Enumerable.Repeat(close, count));
            foreach (var (open, close) in new[] { ("!", ""), ("(", ")"), ("[", "]"), ("{a:", "}"), ("to_array(", ")"), ("[?", "]"), ("map(&", ",@)"), ("[*][", "]"), ("a==(", ")") })
            {
                var count = 1;
                while (Record.Exception(() => JmesPathEngine.Parse(Nest(open, close, count + 1))) is null) count++;
                Assert.InRange(count, JmesPathEngine.MaxNesting / 2 - 1, JmesPathEngine.MaxNesting - 1);
                // The document does not fit every expression and most results have too many levels.
                Assert.True(Record.Exception(() => JsonQuery.JmesPath(Parse("[[1]]"), Nest(open, close, count))) is null or InvalidOperationException);
                var longest = Nest(open, close, (JsonQuery.MaxExpressionLength - 1) / (open.Length + close.Length));
                Assert.Contains("nested parts", Assert.Throws<ArgumentException>(() => JsonQuery.JmesPath(Parse("1"), longest)).Message);
            }
            // These parts follow each other and may fill the whole expression.
            foreach (var part in new[] { ".a", "[0]", "[]", "[*]", "|a", "||a", "&&a", "==a", "[?a]", ".*" })
            {
                var chain = "a" + string.Concat(Enumerable.Repeat(part, part is "[*]" or "[?a]" or ".*" ? 100 : (JsonQuery.MaxExpressionLength - 1) / part.Length));
                Assert.NotNull(JsonQuery.JmesPath(Parse("""{"a":[]}"""), chain));
            }
        }), 256 * 1024);
        worker.Start();
        worker.Join();
        Assert.Null(error);
    }
}
