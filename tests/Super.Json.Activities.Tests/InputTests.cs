using System.Activities;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Newtonsoft.Json.Linq;
using Xunit;
using static Super.Json.Activities.Tests.Workflow;

namespace Super.Json.Activities.Tests;

public sealed class InputTests
{
    private static JToken Merge(object document) =>
        (JToken)Run(new MergeJson(), ("Document", document), ("Patch", "{}"))["Result"];

    [Theory]
    [InlineData("")]
    [InlineData("{'secret-value':1}")]
    [InlineData("""{"secret-value":1,"secret-value":2}""")]
    [InlineData("""{"secret-value":1,}""")]
    [InlineData("""{"secret-value":NaN}""")]
    [InlineData("""{"secret-value":1} 2""")]
    [InlineData("""/* secret-value */ {}""")]
    [InlineData("""{"secret-value":1e400}""")]
    [InlineData("""{"secret-value":"\ud800"}""")]
    public void RejectsTextThatIsNotOneStrictDocument(string text)
    {
        foreach (var error in new[]
        {
            Assert.Throws<ArgumentException>(() => Merge(text)),
            Assert.Throws<ArgumentException>(() => Run(new QueryJson<string>(), ("Document", text), ("Query", "$"))),
            Assert.Throws<ArgumentException>(() => JsonComparer.Compare(text, "{}"))
        })
            Assert.DoesNotContain("secret-value", error.ToString());
    }

    [Fact]
    public void NamesThePositionOfASyntaxError() =>
        Assert.Contains("Check line 2, byte 3.", Assert.Throws<ArgumentException>(() => Merge("{\n  a: 1\n}")).Message);

    [Fact]
    public void KeepsDatesLargeIntegersAndMemberOrder()
    {
        const string text = """{"z":"2026-12-01T08:00:00+05:00","a":123456789012345678901234567890,"$type":"System.Object","e":""}""";
        var result = Merge(text);
        Assert.Equal(text, Text(result));
        Assert.Equal(JTokenType.String, result["z"]!.Type);
        Assert.Contains("too long", Assert.Throws<ArgumentException>(() => Merge(new string('9', 400))).Message);
    }

    [Fact]
    public void AcceptsSixtyFourLevelsAndNoMore()
    {
        static string Nested(int levels) => new string('[', levels) + new string(']', levels);
        static JToken Token(int levels)
        {
            JToken token = new JArray();
            while (--levels > 0) token = new JArray(token);
            return token;
        }

        Merge(Nested(64));
        Merge(Token(64));
        Assert.Contains("64 levels", Assert.Throws<ArgumentException>(() => Merge(Nested(65))).Message);
        Assert.Contains("64 levels", Assert.Throws<ArgumentException>(() => Merge(Token(65))).Message);
        // The check itself must not recurse. A clone of this token would overflow the stack.
        Assert.Throws<ArgumentException>(() => Merge(Token(200_000)));

        // An edit cannot build a document that the next activity would refuse.
        Assert.Contains("64 levels", Assert.Throws<InvalidOperationException>(() => Run(new SetJsonValue(),
            ("Document", "{}"), ("Pointer", "/a"), ("Value", Nested(64)), ("ValueIsJson", true))).Message);
        Assert.Throws<InvalidOperationException>(() => Run(new SetJsonValue(), ("Document", "{}"),
            ("Pointer", string.Concat(Enumerable.Repeat("/a", 100_000))), ("Value", 1), ("CreateParents", true)));
    }

    // System.Text.Json passes a token inside a dictionary to Json.NET, which writes it recursively.
    [Theory]
    [InlineData(65)]
    [InlineData(200_000)]
    public void ADeepTokenInsideADictionaryIsAnInputError(int levels)
    {
        JToken token = new JArray(), member = new JObject();
        for (var i = 1; i < levels; i++) (token, member) = (new JArray(token), new JObject { ["a"] = member });
        foreach (var deep in new[] { token, member })
        {
            var data = new Dictionary<string, object> { ["secret-value"] = deep };
            foreach (var error in new Exception[]
            {
                Assert.Throws<ArgumentException>(() => Merge(data)),
                Assert.Throws<ArgumentException>(() => Run(new SetJsonValue(), ("Document", "{}"), ("Pointer", "/a"), ("Value", data)))
            })
            {
                Assert.Contains("more than 64 levels", error.Message);
                Assert.DoesNotContain("secret-value", error.ToString());
            }
            foreach (var input in new object[] { data, deep })
                Assert.Contains("at most 64 levels", Assert.Single(JsonSchemaValidator.Validate(input, "{}")).Message);
        }
    }

    [Fact]
    public void AcceptsTokensAndDictionariesAndRejectsOtherObjects()
    {
        using var element = JsonDocument.Parse("""{"a":1}""");
        foreach (var document in new object[] { """{"a":1}""", new JObject { ["a"] = 1 }, element.RootElement,
            new Dictionary<string, object> { ["a"] = 1 }, new Dictionary<string, int> { ["a"] = 1 } })
            Assert.Equal("""{"a":1}""", Text(Merge(document)));
        foreach (var document in new object[] { 1, new[] { 1 }, new Dictionary<int, int>(), new JRaw("{}"), JValue.CreateUndefined(),
            new JValue(double.NaN), new JArray(new JConstructor("Date")), default(JsonElement),
            new Dictionary<string, object> { ["a"] = double.PositiveInfinity },
            new Dictionary<string, object> { ["a"] = new JConstructor("Date") } })
            Assert.Throws<ArgumentException>(() => Merge(document));
        Assert.Contains("Document has no value", Assert.Throws<ArgumentNullException>(() => Merge(null!)).Message);
    }

    [Fact]
    public void EveryActivityStatesItsRequiredInputs()
    {
        foreach (var activity in new Activity[] { new QueryJson<int>(), new SetJsonValue(), new RemoveJsonValue(), new MergeJson(),
            new PatchJson(), new CompareJson(), new ReadJsonLines(), new WriteJsonLines() })
            Assert.ThrowsAny<ArgumentException>(() => WorkflowInvoker.Invoke(activity));
    }

    // Json.NET 13.0.4 added ToString(Formatting) and WriteTo(JsonWriter). A host that already loaded an earlier
    // 13.0 release lacks them, although the assembly version is the same. The older overloads work with all of them.
    [Fact]
    public void AvoidsTheTokenOverloadsThatOlderHostsLack()
    {
        using var file = new PEReader(File.OpenRead(typeof(QueryJson<>).Assembly.Location));
        var metadata = file.GetMetadataReader();
        var members = metadata.MemberReferences.Select(metadata.GetMemberReference)
            .Where(member => member.Parent.Kind == HandleKind.TypeReference &&
                metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)member.Parent).Name) == nameof(JToken))
            .Select(member =>
            {
                var signature = metadata.GetBlobReader(member.Signature);
                signature.ReadSignatureHeader();
                return (metadata.GetString(member.Name), signature.ReadCompressedInteger());
            }).ToArray();
        Assert.Contains((nameof(JToken.WriteTo), 2), members);
        Assert.DoesNotContain((nameof(JToken.WriteTo), 1), members);
        Assert.DoesNotContain((nameof(JToken.ToString), 1), members);
    }
}
