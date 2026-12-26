using System.Activities;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Super.Data.Activities.Tests;

public sealed class YamlTests : Folder
{
    private static JToken Read(string yaml, bool all = false) => YamlText.ToToken(YamlText.ToJson(yaml, all, indented: false));
    private static string Text(JToken token) => token.ToString(Formatting.None, []);

    [Fact]
    public void ReadsTypedValues()
    {
        var result = (JObject)Read("""
            # Settings
            queue: Invoices
            retries: 30
            limit: 0.1
            total: 12345678901234567890.123456789
            big: 123456789012345678901234567890
            code: 007
            enabled: true
            country: no
            due: 2024-12-31
            nothing:
            steps: [read, "write"]
            script: |
              line 1
              line 2
            """);
        Assert.Equal("Invoices", (string?)result["queue"]);
        Assert.Equal((JTokenType.Integer, 30L), (result["retries"]!.Type, (long)result["retries"]!));
        Assert.Equal((JTokenType.Float, 0.1), (result["limit"]!.Type, (double)result["limit"]!));
        // A double would lose the last digits.
        Assert.Equal(12345678901234567890.123456789m, (decimal)result["total"]!);
        Assert.Equal("123456789012345678901234567890", Convert.ToString(((JValue)result["big"]!).Value, CultureInfo.InvariantCulture));
        // Words and dates of older YAML versions stay text, and so does a code with zeros.
        Assert.Equal(["007", "no", "2024-12-31"], new[] { "code", "country", "due" }.Select(key => ((JValue)result[key]!).Value));
        Assert.Equal(true, ((JValue)result["enabled"]!).Value);
        Assert.Equal(JTokenType.Null, result["nothing"]!.Type);
        Assert.Equal("""["read","write"]""", Text(result["steps"]!));
        Assert.Equal("line 1\nline 2", ((string?)result["script"])!.TrimEnd('\n'));
    }

    [Theory]
    [InlineData("3", typeof(long))]
    [InlineData("-9223372036854775808", typeof(long))]
    [InlineData("9223372036854775807", typeof(long))]
    [InlineData("9223372036854775808", typeof(System.Numerics.BigInteger))]
    [InlineData("0.5", typeof(double))]
    [InlineData("0.12345678901234567891", typeof(decimal))]
    public void ANumberHasTheSmallestType(string yaml, Type type)
    {
        var value = ((JValue)Read(yaml)).Value;
        Assert.IsType(type, value);
        Assert.Equal(yaml, Convert.ToString(value, CultureInfo.InvariantCulture));
    }

    // The ends of mappings and lists are no keys or values, so they do not count.
    [Fact]
    public void TheLimitCountsKeysAndValues()
    {
        Assert.Equal(999_999, ((JArray)Read("[" + string.Concat(Enumerable.Repeat("[],", 999_999)) + "]")).Count);
        Assert.Contains("more than 1000000 keys and values", Assert.Throws<FormatException>(() => Read("[" + string.Concat(Enumerable.Repeat("[],", 1_000_000)) + "]")).Message);
    }

    [Theory]
    [InlineData("!!python/object/apply:os.system [\"echo 1\"]")]
    [InlineData("!System.Diagnostics.Process {}")]
    [InlineData("value: !<tag:yaml.org,2002:clr/System.IO.FileInfo> C:\\file")]
    [InlineData("- !secret name")]
    [InlineData("!x key: 1")]
    public void CustomTypeTagsAreRejected(string yaml)
    {
        foreach (var read in new Action[] { () => Read(yaml), () => WorkflowInvoker.Invoke(new ReadYaml { Text = yaml }), () => WorkflowInvoker.Invoke(new ConvertYamlToJson { Text = yaml }) })
        {
            var error = Assert.Throws<FormatException>(read);
            Assert.Contains("tag", error.Message);
            Assert.DoesNotContain("System.", error.Message);
        }
    }

    [Fact]
    public void ThreeSpellingsOfAWordHaveAType() => Assert.Equal("""[true,true,true,"tRuE",false,false,false,"fAlSe",null,null,null,null,"nUlL"]""",
        Text(Read("[true, True, TRUE, tRuE, false, False, FALSE, fAlSe, null, Null, NULL, ~, nUlL]")));

    [Theory]
    [InlineData("!!int 1", "1")]
    [InlineData("!!int \"-20\"", "-20")]
    [InlineData("!!int 1.5", null)]
    [InlineData("!!int 1.0", null)]
    [InlineData("!!int 1e3", null)]
    [InlineData("!!int 1E3", null)]
    [InlineData("!!int x", null)]
    [InlineData("!!float 1", "1")]
    [InlineData("!!float 1.5e3", "1.5e3")]
    [InlineData("!!float true", null)]
    [InlineData("!!bool True", "true")]
    [InlineData("!!bool 1", null)]
    [InlineData("!!bool tRuE", null)]
    [InlineData("!!null ~", "null")]
    [InlineData("!!null 0", null)]
    [InlineData("!!str 1.5", "\"1.5\"")]
    public void AStandardTagMustMatchItsValue(string yaml, string? json)
    {
        if (json != null) Assert.Equal(json, YamlText.ToJson(yaml, false, indented: false));
        else Assert.Contains("does not match its tag", Assert.Throws<FormatException>(() => YamlText.ToJson(yaml, false, indented: false)).Message);
    }

    [Fact]
    public void AliasesAreExpandedWithinALimit()
    {
        Assert.Equal("""{"base":{"a":1},"copy":{"a":1}}""", Text(Read("base: &b {a: 1}\ncopy: *b\n")));
        // Nine levels of ten aliases are a billion values.
        var bomb = "a0: &a0 [x]\n" + string.Concat(Enumerable.Range(1, 9).Select(i => $"a{i}: &a{i} [{string.Join(", ", Enumerable.Repeat($"*a{i - 1}", 10))}]\n"));
        Assert.Throws<FormatException>(() => Read(bomb));
        Assert.Throws<FormatException>(() => Read("a: &a [*a]"));
        // The limit counts for all documents of a text together.
        var document = "a0: &a0 [x, x, x, x, x, x, x, x, x, x]\n" + string.Concat(Enumerable.Range(1, 4).Select(i => $"a{i}: &a{i} [{string.Join(", ", Enumerable.Repeat($"*a{i - 1}", 10))}]\n"));
        Assert.Equal(5, ((JObject)Read(document)).Count);
        Assert.Contains("too large", Assert.Throws<FormatException>(() => Read(string.Join("---\n", Enumerable.Repeat(document, 10)), all: true)).Message);
    }

    [Fact]
    public void MergeKeysAreResolvedWithinALimit()
    {
        Assert.Equal("""{"job":{"retries":5,"queue":"A","host":"x"}}""", Text(new JObject(((JObject)Read("""
            base: &base {queue: A, retries: 3}
            other: &other {queue: B, host: x}
            job:
              <<: [*base, *other]
              retries: 5
            """)).Property("job")!)));
        // Every key exists already, so the result stays small while the work grows by the factor 60 with each level.
        string Chain(int levels, string start, string rest) => $"a0: &a0 {start}\n" + string.Concat(Enumerable.Range(1, levels).Select(i =>
            $"a{i}: &a{i} {{{rest}<<: [{string.Join(", ", Enumerable.Repeat($"*a{i - 1}", 60))}]}}\n"));
        Assert.Contains("merge keys", Assert.Throws<FormatException>(() => Read(Chain(7, "{k: v}", ""))).Message);
        Assert.Contains("merge keys", Assert.Throws<FormatException>(() => Read(Chain(7, "{}", ""))).Message);
        // Long keys cost time too.
        Assert.Contains("merge keys", Assert.Throws<FormatException>(() => Read(Chain(2, $"{{? {new string('k', 100_000)} : v}}", ""))).Message);
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    [InlineData("utf-32BE")]
    public void AByteOrderMarkDoesNotHideWrongBytes(string name)
    {
        var encoding = System.Text.Encoding.GetEncoding(name);
        byte[] content = [.. encoding.GetPreamble(), .. encoding.GetBytes("a: Größe")];
        File.WriteAllBytes(At("a.yaml"), content);
        Assert.Equal("a: Größe", YamlText.ReadFile(At("a.yaml")));
        // A text cannot end in the middle of a character, and half of a surrogate pair is none.
        File.WriteAllBytes(At("a.yaml"), [.. content, .. name switch { "utf-8" => new byte[] { 0xC3 }, "utf-16" => [0, 0xD8, 0x41, 0], "utf-16BE" => [0xD8, 0, 0, 0x41], _ => [0xFF, 0xFF, 0xFF, 0xFF] }]);
        Assert.Contains("does not match its encoding", Assert.Throws<InvalidDataException>(() => YamlText.ReadFile(At("a.yaml"))).Message);
    }

    [Theory]
    [InlineData("a: 1\na: 2")]
    [InlineData("a: [1")]
    [InlineData("a: 1\n---\nb: 2")]
    [InlineData("a:\n\t- b")]
    public void InvalidTextFails(string yaml) => Assert.StartsWith("The YAML text ", Assert.Throws<FormatException>(() => Read(yaml)).Message);

    [Fact]
    public void DeepNestingFails() => Assert.Throws<FormatException>(() => Read(new string('[', 5000) + new string(']', 5000)));

    [Fact]
    public void AllDocumentsBecomeAnArray()
    {
        Assert.Equal("""[{"a":1},2,null]""", Text(Read("a: 1\n---\n2\n---\n", all: true)));
        Assert.Equal("[]", Text(Read("", all: true)));
        Assert.Equal(JTokenType.Null, Read("").Type);
        Assert.Equal(JTokenType.Null, Read("# only a comment").Type);
    }

    [Fact]
    public void ConversionKeepsEveryDigit()
    {
        var json = (string)WorkflowInvoker.Invoke(new ConvertYamlToJson { Text = "pi: 3.14159265358979323846264338327950288419716939937510\nname: Größe\n" })["Json"];
        Assert.Equal("""{"pi":3.14159265358979323846264338327950288419716939937510,"name":"Größe"}""", json);
        Assert.Contains("\n", (string)WorkflowInvoker.Invoke(new ConvertYamlToJson { Text = "a: 1", Indented = true })["Json"]);
        // A token has no type for this number.
        Assert.Contains("more digits than .NET can keep", Assert.Throws<FormatException>(() => Read("pi: 3.14159265358979323846264338327950288419716939937510")).Message);
    }

    [Theory]
    [InlineData("""{"a":1,"b":[true,null,1.50,-3e10],"c":{"d":[]},"e":{},"f":[[1,2],[{"g":"h"}]]}""")]
    [InlineData("""["yes","No","null","~","","1","1.5","0x1F","007","1_000","12:30","2024-12-31",".nan","true","- a","# b","a: b","a #b","*x","&x","!x","%x","@x","`x"," x","x ","'","\"","\\","\u0000","\u0085","\u2028","\uFEFF","😀","a\tb","=","<<","...","---"]""")]
    [InlineData("""{"yes":1,"1":2,"a b":3,"":4,"x: y":5,"multi\nline":6}""")]
    [InlineData("""{"block":"line 1\n  line 2\n\nline 4\n","end":"a\nb","spaces":"a \nb","start":"\na","lead":" a\nb","keep":"a\n\n"}""")]
    [InlineData("\"text\"")]
    [InlineData("null")]
    [InlineData("12345678901234567890.12345")]
    public void WrittenTextReadsBackTheSame(string json)
    {
        var yaml = YamlText.FromValue(json);
        Assert.Equal(json, YamlText.ToJson(yaml, false, false).Replace("\\u0022", "\\\""), JsonEqual);
    }

    private static readonly IEqualityComparer<string> JsonEqual = EqualityComparer<string>.Create((left, right) =>
        Newtonsoft.Json.Linq.JToken.DeepEquals(JToken.Parse(left!), JToken.Parse(right!)));

    [Fact]
    public void WritesReadableText()
    {
        var value = JObject.Parse("""{"queue":"Invoices","retries":3,"country":"no","zip":"01067","steps":[{"name":"Read file","on":true}],"empty":[],"script":"a\nb\n"}""");
        Assert.Equal("""
            queue: Invoices
            retries: 3
            country: "no"
            zip: "01067"
            steps:
            - name: Read file
              "on": true
            empty: []
            script: |
              a
              b

            """.ReplaceLineEndings("\n"), YamlText.FromValue(value));
    }

    [Fact]
    public void WritesCollectionsAndFiles()
    {
        var value = new Dictionary<string, object> { ["amount"] = 1.10m, ["when"] = new DateTime(2024, 1, 2), ["names"] = new[] { "a", "b" } };
        File.WriteAllText(At("a.yaml"), "old");
        var text = (string)WorkflowInvoker.Invoke(new WriteYaml { Value = new InArgument<object>(_ => value), FilePath = At("a.yaml") })["Text"];
        Assert.Equal("amount: 1.10\nwhen: \"2024-01-02T00:00:00\"\nnames:\n- a\n- b\n", text);
        Assert.Equal(text, File.ReadAllText(At("a.yaml")));
        var back = (JToken)WorkflowInvoker.Invoke(new ReadYaml { FilePath = At("a.yaml") })["Result"];
        Assert.Equal(1.10m, (decimal)back["amount"]!);
        Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new WriteYaml { Value = new InArgument<object>(_ => "{") }));
        Assert.Throws<ArgumentException>(() => YamlText.FromValue(new JValue(double.NaN)));
        Assert.Equal(["a.yaml"], Names);
    }

    [Fact]
    public void ExactlyOneInputIsNeeded()
    {
        Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new ReadYaml()));
        Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new ReadYaml { Text = "a", FilePath = "b" }));
        Assert.Throws<FileNotFoundException>(() => WorkflowInvoker.Invoke(new ReadYaml { FilePath = At("none.yaml") }));
        File.WriteAllBytes(At("a.yaml"), [0xC3, 0x28]);
        Assert.Contains("does not match its encoding", Assert.Throws<InvalidDataException>(() => WorkflowInvoker.Invoke(new ReadYaml { FilePath = At("a.yaml") })).Message);
        using (var large = File.Create(At("large.yaml"))) large.SetLength(17 << 20);
        Assert.Contains("larger than 16 MiB", Assert.Throws<InvalidDataException>(() => WorkflowInvoker.Invoke(new ReadYaml { FilePath = At("large.yaml") })).Message);
    }
}
