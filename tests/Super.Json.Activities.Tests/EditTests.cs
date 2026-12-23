using System.Collections;
using Newtonsoft.Json.Linq;
using Xunit;
using static Super.Json.Activities.Tests.Workflow;

namespace Super.Json.Activities.Tests;

public sealed class EditTests
{
    private const string Order = """{"id":"A17","customer":{"city":"Cluj"},"lines":[1,2],"a/b":{"~":0},"":"empty"}""";

    private static string Set(object document, string pointer, object? value, bool json = false, bool createParents = false) =>
        Text(Run(new SetJsonValue(), ("Document", document), ("Pointer", pointer), ("Value", value),
            ("ValueIsJson", json), ("CreateParents", createParents))["Result"]);

    [Theory]
    [InlineData("/customer/city", "Iasi", """{"id":"A17","customer":{"city":"Iasi"},"lines":[1,2],"a/b":{"~":0},"":"empty"}""")]
    [InlineData("/customer/zip", null, """{"id":"A17","customer":{"city":"Cluj","zip":null},"lines":[1,2],"a/b":{"~":0},"":"empty"}""")]
    [InlineData("/lines/0", 9, """{"id":"A17","customer":{"city":"Cluj"},"lines":[9,2],"a/b":{"~":0},"":"empty"}""")]
    [InlineData("/lines/2", 3, """{"id":"A17","customer":{"city":"Cluj"},"lines":[1,2,3],"a/b":{"~":0},"":"empty"}""")]
    [InlineData("/lines/-", 3, """{"id":"A17","customer":{"city":"Cluj"},"lines":[1,2,3],"a/b":{"~":0},"":"empty"}""")]
    [InlineData("/a~1b/~0", 5, """{"id":"A17","customer":{"city":"Cluj"},"lines":[1,2],"a/b":{"~":5},"":"empty"}""")]
    [InlineData("/", "x", """{"id":"A17","customer":{"city":"Cluj"},"lines":[1,2],"a/b":{"~":0},"":"x"}""")]
    [InlineData("", "x", "\"x\"")]
    public void SetsMembersItemsAndTheDocument(string pointer, object? value, string expected)
    {
        var token = Parse(Order);
        Assert.Equal(expected, Set(Order, pointer, value));
        Assert.Equal(expected, Set(token, pointer, value));
        Assert.Equal(Order, Text(token));
    }

    [Fact]
    public void KeepsTheJsonFormOfWorkflowValues()
    {
        Assert.Equal("""{"a":"[1]"}""", Set("{}", "/a", "[1]"));
        Assert.Equal("""{"a":[1]}""", Set("{}", "/a", "[1]", json: true));
        Assert.Equal("""{"a":{"b":[1,"x"]}}""", Set("{}", "/a", new Dictionary<string, object> { ["b"] = new ArrayList { 1, "x" } }));
        Assert.Equal("""{"a":"2026-12-01T08:00:00Z"}""", Set("{}", "/a", new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc)));
        // A double would round the last digits.
        Assert.Equal("""{"a":12345678901234567.89}""", Set("{}", "/a", 12345678901234567.89m));
        var value = new JObject { ["b"] = 1 };
        var result = Run(new SetJsonValue(), ("Document", "{}"), ("Pointer", "/a"), ("Value", value));
        value["b"] = 2;
        Assert.Equal("""{"a":{"b":1}}""", Text(result["Result"]));
        Assert.Throws<ArgumentException>(() => Set("{}", "/a", 1, json: true));
        Assert.Throws<ArgumentException>(() => Set("{}", "/a", "{'a':1}", json: true));
        Assert.Throws<ArgumentException>(() => Set("{}", "/a", double.NaN));
    }

    [Fact]
    public void CreatesParentObjectsOnlyOnRequest()
    {
        Assert.Contains("parent", Assert.Throws<InvalidOperationException>(() => Set("{}", "/a/b/c", 1)).Message);
        Assert.Equal("""{"a":{"b":{"c":1}}}""", Set("{}", "/a/b/c", 1, createParents: true));
        Assert.Equal("""{"a":[{"b":{"c":1}}]}""", Set("""{"a":[{}]}""", "/a/0/b/c", 1, createParents: true));
        // An array item is never invented and a value is never replaced by a container.
        Assert.Throws<InvalidOperationException>(() => Set("""{"a":[]}""", "/a/0/b", 1, createParents: true));
        Assert.Throws<InvalidOperationException>(() => Set("""{"a":"text"}""", "/a/b", 1, createParents: true));
    }

    [Theory]
    [InlineData("lines")]
    [InlineData("/a~2b")]
    [InlineData("/a~")]
    public void RejectsAnInvalidPointer(string pointer)
    {
        Assert.StartsWith("Pointer is invalid.", Assert.Throws<ArgumentException>(() => Set(Order, pointer, 1)).Message);
        Assert.Throws<ArgumentException>(() => Run(new RemoveJsonValue(), ("Document", Order), ("Pointer", pointer)));
    }

    [Theory]
    [InlineData("/lines/3")]
    [InlineData("/lines/-1")]
    [InlineData("/lines/01")]
    [InlineData("/lines/1e0")]
    [InlineData("/lines/\u0661")]
    [InlineData("/lines/4294967296")]
    [InlineData("/lines/99999999999999999999")]
    [InlineData("/id/0")]
    public void RejectsAPositionThatDoesNotExist(string pointer)
    {
        Assert.Throws<InvalidOperationException>(() => Set(Order, pointer, 1));
        var result = Run(new RemoveJsonValue(), ("Document", Order), ("Pointer", pointer));
        Assert.Equal(false, result["Removed"]);
        Assert.Equal(Order, Text(result["Result"]));
    }

    [Fact]
    public void RemovesMembersAndItemsFromACopy()
    {
        var token = Parse(Order);
        var result = Run(new RemoveJsonValue(), ("Document", token), ("Pointer", "/lines/0"));
        Assert.Equal(true, result["Removed"]);
        Assert.Equal("[2]", Text(((JToken)result["Result"])["lines"]));
        result = Run(new RemoveJsonValue(), ("Document", token), ("Pointer", "/customer"));
        Assert.Null(((JToken)result["Result"])["customer"]);
        Assert.Equal(Order, Text(token));
        Assert.Throws<InvalidOperationException>(() => Run(new RemoveJsonValue(), ("Document", token), ("Pointer", "")));
    }

    [Fact]
    public void AStringVariableWithoutAValueRemovesTheMember()
    {
        var patch = new JObject { ["note"] = (string?)null, ["list"] = new JArray(new JValue((string?)null)) };
        Assert.Equal(JTokenType.String, patch["note"]!.Type);
        Assert.Equal("""{"a":1,"list":[null]}""", Text(Run(new MergeJson(), ("Document", """{"note":1,"a":1}"""), ("Patch", patch))["Result"]));
    }

    // RFC 7396, Appendix A. RFC 7386 has the same table.
    [Theory]
    [InlineData("""{"a":"b"}""", """{"a":"c"}""", """{"a":"c"}""")]
    [InlineData("""{"a":"b"}""", """{"b":"c"}""", """{"a":"b","b":"c"}""")]
    [InlineData("""{"a":"b"}""", """{"a":null}""", "{}")]
    [InlineData("""{"a":"b","b":"c"}""", """{"a":null}""", """{"b":"c"}""")]
    [InlineData("""{"a":["b"]}""", """{"a":"c"}""", """{"a":"c"}""")]
    [InlineData("""{"a":"c"}""", """{"a":["b"]}""", """{"a":["b"]}""")]
    [InlineData("""{"a":{"b":"c"}}""", """{"a":{"b":"d","c":null}}""", """{"a":{"b":"d"}}""")]
    [InlineData("""{"a":[{"b":"c"}]}""", """{"a":[1]}""", """{"a":[1]}""")]
    [InlineData("""["a","b"]""", """["c","d"]""", """["c","d"]""")]
    [InlineData("""{"a":"b"}""", """["c"]""", """["c"]""")]
    [InlineData("""{"a":"foo"}""", "null", "null")]
    [InlineData("""{"a":"foo"}""", "\"bar\"", "\"bar\"")]
    [InlineData("""{"e":null}""", """{"a":1}""", """{"e":null,"a":1}""")]
    [InlineData("[1,2]", """{"a":"b","c":null}""", """{"a":"b"}""")]
    [InlineData("{}", """{"a":{"bb":{"ccc":null}}}""", """{"a":{"bb":{}}}""")]
    // Section 2 and 3: a null inside an array is a value, and nested objects keep their other members.
    [InlineData("{}", """{"a":[null,{"b":null}]}""", """{"a":[null,{"b":null}]}""")]
    [InlineData("""{"a":{"b":{"c":1,"d":2}},"e":3}""", """{"a":{"b":{"c":null}}}""", """{"a":{"b":{"d":2}},"e":3}""")]
    public void MergesTheExamplesOfTheRfc(string document, string patch, string expected)
    {
        var (target, changes) = (Parse(document), Parse(patch));
        foreach (var inputs in new[] { (Document: (object)document, Patch: (object)patch), (Document: target, Patch: changes) })
            Assert.Equal(expected, Text(Run(new MergeJson(), ("Document", inputs.Document), ("Patch", inputs.Patch))["Result"]));
        Assert.Equal((document, patch), (Text(target), Text(changes)));
    }
}
