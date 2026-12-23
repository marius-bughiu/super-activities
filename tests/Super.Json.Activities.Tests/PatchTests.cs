using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using Xunit;
using static Super.Json.Activities.Tests.Workflow;

namespace Super.Json.Activities.Tests;

public sealed class PatchTests
{
    private static JToken Apply(string document, string patch) =>
        (JToken)Run(new PatchJson(), ("Document", document), ("Patch", patch))["Result"];

    // See JsonPatchSuite/README.md for the source and the license.
    [Theory]
    [InlineData("tests.json", 95, "DE3DCE3D0D5029FED83007E50B54607750DD3D1478D3C59CA35FDC18FB1A04AE")]
    [InlineData("spec_tests.json", 17, "A26B050292207033E5CCCC5D6102B7BD6F8ADD7DB0D0680E5D46A7ECF40A8C7B")]
    public void PassesThePublicTestSuite(string file, int count, string digest)
    {
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "JsonPatchSuite", file));
        // Git may check the text out with Windows line breaks.
        var text = System.Text.Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n");
        Assert.Equal(digest, Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))));

        // Two disabled cases repeat a member name, so the strict parser cannot load the file.
        var cases = JArray.Load(new Newtonsoft.Json.JsonTextReader(new StringReader(text)) { DateParseHandling = Newtonsoft.Json.DateParseHandling.None },
            new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Ignore });
        Assert.Equal(count, cases.Count);
        foreach (var test in cases)
        {
            var name = $"{file} {cases.IndexOf(test)} {test["comment"]}";
            if ((string?)test["error"] is "operation has two 'op' members" or "patch has two 'op' members") continue;
            JToken? result = null;
            var error = Record.Exception(() => result = JsonPatch.Apply(test["doc"]!, test["patch"]!));
            if (test["error"] is not null) Assert.True(error is InvalidOperationException, $"{name} must fail");
            else Assert.True(error is null && (test["expected"] is not { } expected || JsonComparer.AreEqual(expected, result!)), $"{name}: {error}");
        }
    }

    [Theory]
    [InlineData("""[{"op":"remove","path":"/baz","op":"add","value":1}]""")]
    [InlineData("""{"op":"remove","path":"/baz"}""")]
    [InlineData("[")]
    public void RejectsADocumentThatIsNotAPatch(string patch) =>
        Assert.Throws<ArgumentException>(() => Apply("""{"baz":1}""", patch));

    [Theory]
    [InlineData("""[{"op":"replace","path":"/a","value":2},{"op":"test","path":"/a","value":"private-value"}]""", "Patch operation 2 (test) failed: the target has another value.")]
    [InlineData("""[1]""", "Patch operation 1 failed: the operation is not a JSON object.")]
    [InlineData("""[{"op":"private-value","path":""}]""", "Patch operation 1 failed: op must be")]
    [InlineData("""[{"path":""}]""", "Patch operation 1 failed: op must be a JSON string.")]
    [InlineData("""[{"op":"move","from":"/o","path":"/o/x"}]""", "moved into itself")]
    [InlineData("""[{"op":"remove","path":""}]""", "whole document")]
    [InlineData("""[{"op":"remove","path":"/l/-"}]""", "needs a position")]
    [InlineData("""[{"op":"add","path":"/a/x","value":1}]""", "neither an object nor an array")]
    public void NamesTheFailedOperationAndChangesNothing(string patch, string message)
    {
        const string document = """{"a":1,"o":{},"l":[1]}""";
        var token = Parse(document);
        var error = Assert.Throws<InvalidOperationException>(() => Run(new PatchJson(), ("Document", token), ("Patch", patch)));
        Assert.Contains(message, error.Message);
        Assert.DoesNotContain("private-value", error.ToString());
        Assert.Equal(document, Text(token));
    }

    [Theory]
    [InlineData("""{"a":1}""", """[{"op":"move","from":"/a","path":""}]""", "1")]
    [InlineData("""{"a":1}""", """[{"op":"move","from":"/a","path":"/a"}]""", """{"a":1}""")]
    [InlineData("""{"a":1}""", """[{"op":"copy","from":"","path":"/b"}]""", """{"a":1,"b":{"a":1}}""")]
    [InlineData("[1,2,3]", """[{"op":"move","from":"/0","path":"/2"}]""", "[2,3,1]")]
    [InlineData("""{"a":[1]}""", """[{"op":"copy","from":"/a","path":"/b"},{"op":"add","path":"/b/-","value":2}]""", """{"a":[1],"b":[1,2]}""")]
    // RFC 6902 compares numbers by value and strings by code points.
    [InlineData("""{"a":100}""", """[{"op":"test","path":"/a","value":1.0e2}]""", """{"a":100}""")]
    public void MovesAndCopiesValues(string document, string patch, string expected) =>
        Assert.Equal(expected, Text(Apply(document, patch)));

    [Fact]
    public void LimitsHowMuchAPatchCanGrow()
    {
        // Each operation would double the document. 40 of them would need a trillion values.
        var bomb = "[" + string.Join(",", Enumerable.Repeat("""{"op":"copy","from":"/a","path":"/a/-"}""", 40)) + "]";
        Assert.Contains("1000000 values", Assert.Throws<InvalidOperationException>(() => Apply("""{"a":[1]}""", bomb)).Message);
        var nested = "[" + string.Join(",", Enumerable.Repeat("""{"op":"move","from":"/a","path":"/b"},{"op":"add","path":"/a","value":{}},{"op":"move","from":"/b","path":"/a/b"}""", 70)) + "]";
        Assert.Contains("64 levels", Assert.Throws<InvalidOperationException>(() => Apply("""{"a":{}}""", nested)).Message);
    }
}
