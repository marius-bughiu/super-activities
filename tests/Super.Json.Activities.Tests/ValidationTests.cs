using System.Activities;
using System.Collections;
using System.Collections.Immutable;
using System.Runtime.Serialization;
using System.Text.Json;
using Newtonsoft.Json.Linq;
using Xunit;
using static Super.Json.Activities.JsonSchemaValidator;

namespace Super.Json.Activities.Tests;

public sealed class ValidationTests
{
    private const string Order = """
        {
          "type": "object",
          "properties": {
            "lines": {
              "type": "array",
              "items": { "$ref": "#/definitions/line" }
            }
          },
          "required": ["orderId"],
          "additionalProperties": false,
          "definitions": {
            "line": {
              "required": ["quantity"],
              "properties": { "quantity": { "type": "integer", "minimum": 1 } }
            }
          }
        }
        """;
    private const string BadOrder = """{"lines":[{},{"quantity":0},{"quantity":"private-value"}],"extra":4}""";

    private static IDictionary<string, object> Invoke(object data, string schema, bool? throwOnInvalid = null)
    {
        var inputs = new Dictionary<string, object> { ["Data"] = data, ["Schema"] = schema };
        if (throwOnInvalid.HasValue) inputs["ThrowOnInvalid"] = throwOnInvalid.Value;
        return WorkflowInvoker.Invoke(new ValidateJsonSchema(), inputs, TimeSpan.FromSeconds(15));
    }

    [Fact]
    public void ReportsEveryViolationInAllInputRepresentations()
    {
        using var doc = JsonDocument.Parse(BadOrder);
        object[] inputs = [
            BadOrder, JObject.Parse(BadOrder), doc.RootElement,
            new Dictionary<string, object> { ["extra"] = 4, ["lines"] = JObject.Parse(BadOrder)["lines"]! },
            ImmutableDictionary<string, object>.Empty.Add("extra", 4)
                .Add("lines", new object[] { new JObject(), new { quantity = 0 }, new { quantity = "private-value" } }),
            new Hashtable { ["extra"] = 4, ["lines"] = JObject.Parse(BadOrder)["lines"]! }
        ];
        foreach (var input in inputs)
        {
            var result = Invoke(input, Order);
            Assert.False((bool)result["IsValid"]);
            var errors = Assert.IsType<JsonValidationError[]>(result["Errors"]);
            Assert.Equal([
                ("/extra", "additionalProperties"),
                ("/lines/0/quantity", "required"),
                ("/lines/1/quantity", "minimum"),
                ("/lines/2/quantity", "type"),
                ("/orderId", "required")
            ], errors.Select(e => (e.Pointer, e.Keyword)));
            Assert.All(errors, e => Assert.False(string.IsNullOrWhiteSpace(e.Message)));
            Assert.DoesNotContain("private-value", JsonSerializer.Serialize(errors));
        }
    }

    [Fact]
    public void PassesValidItemsInBothModesWithoutRequiringAnExceptionType()
    {
        foreach (var flag in new[] { false, true })
        {
            var result = Invoke(new Dictionary<string, int> { ["quantity"] = 2 }, """{"required":["quantity"]}""", flag);
            Assert.True((bool)result["IsValid"]);
            Assert.Empty(Assert.IsType<JsonValidationError[]>(result["Errors"]));
        }
    }

    [Fact]
    public void FailsAsConfigurationWhenNoBusinessExceptionTypeIsInstalled()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Invoke(BadOrder, Order, true));
        Assert.Contains("UiPath.System.Activities", error.Message);
        Assert.DoesNotContain("private-value", error.ToString());
    }

    [Fact]
    public void ErrorsSurviveWorkflowSerialization()
    {
        var errors = Validate(BadOrder, Order);
        var serializer = new DataContractSerializer(errors.GetType());
        using var stream = new MemoryStream();
        serializer.WriteObject(stream, errors);
        stream.Position = 0;
        Assert.Equal(errors, (JsonValidationError[])serializer.ReadObject(stream)!);
    }

    [Fact]
    public void PointersEscapeEachPartOnceAndPreserveUnusualNames()
    {
        var errors = Validate("""{"a/b~c":{"d.e[0]":true,"":null}}""", """
            {
              "properties": { "a/b~c": {
                "properties": { "d.e[0]": {"type":"string"}, "":false },
                "required": ["~1", "/", "line\nbreak", "quote\""]
              }},
              "required": [""]
            }
            """);
        Assert.Equal(["/", "/a~1b~0c/", "/a~1b~0c/d.e[0]", "/a~1b~0c/line\nbreak",
            "/a~1b~0c/quote\"", "/a~1b~0c/~01", "/a~1b~0c/~1"], errors.Select(e => e.Pointer));
    }

    [Fact]
    public void NonFiniteJsonNetNumbersNeverBecomeValidStrings()
    {
        foreach (object number in new object[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity,
                     float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            var value = new JValue(number);
            Assert.Equal("json", Assert.Single(Validate(value, """{"type":"string"}""")).Keyword);
            var row = new JObject { ["amount"] = new JArray(value) };
            Assert.Equal("json", Assert.Single(Validate(row, "{}")).Keyword);
            var data = new Dictionary<string, object> { ["line"] = row };
            Assert.Equal("json", Assert.Single(Validate(data, "{}")).Keyword);
        }
        Assert.Empty(Validate(new JValue("NaN"), """{"type":"string"}"""));
        Assert.Empty(Validate(new JValue(0.5), """{"type":"number"}"""));
    }

    [Fact]
    public void JArrayAndScalarTokensKeepTheirTypes()
    {
        var errors = Validate(new JArray(2, false, "4"), """{"items":{"type":"number"}}""");
        Assert.Equal(["/1", "/2"], errors.Select(e => e.Pointer));
        Assert.Empty(Validate(new JValue("42"), """{"const":"42"}"""));
        Assert.Empty(Validate(JValue.CreateNull(), """{"type":"null"}"""));
        Assert.Empty(Validate(""" "42" """, """{"type":"string"}"""));
        Assert.Equal("json", Assert.Single(Validate(JValue.CreateUndefined(), "{}")).Keyword);
        Assert.Equal("json", Assert.Single(Validate(new Dictionary<string, object> { ["x"] = JValue.CreateUndefined() }, "{}")).Keyword);
    }

    [Theory]
    [InlineData("")]
    [InlineData("unquoted")]
    [InlineData("[] {}")]
    [InlineData("[1,]")]
    [InlineData("/*comment*/ 42")]
    [InlineData("""{"x":0,"x":1}""")]
    [InlineData("""{"x":{"a":1,"\u0061":2}}""")]
    [InlineData("""{"\uD800":"v"}""")]
    [InlineData(""" "\uDC00" """)]
    public void MalformedDataIsOneRootError(string input)
    {
        var error = Assert.Single(Validate(input, "true"));
        Assert.Equal("", error.Pointer);
        Assert.Equal("json", error.Keyword);
    }

    [Fact]
    public void UnreadableElementsReportOneRootError()
    {
        var document = JsonDocument.Parse("42");
        var disposed = document.RootElement;
        document.Dispose();
        foreach (object data in new object[] { default(JsonElement), disposed,
            new Dictionary<string, object> { ["value"] = default(JsonElement) } })
        {
            var result = Invoke(data, "{}");
            Assert.False((bool)result["IsValid"]);
            var error = Assert.Single((JsonValidationError[])result["Errors"]);
            Assert.Equal(("", "json"), (error.Pointer, error.Keyword));
        }
    }

    [Fact]
    public void DistinguishesSchemaDependenciesFromMissingDependentProperties()
    {
        var errors = Validate("""{"x":1,"y":"bad"}""", """
            {"dependencies":{"x":{"properties":{"y":{"type":"integer"}}},"y":["z"]}}
            """);
        Assert.Contains(errors, e => e.Pointer == "/y" && e.Keyword == "type");
        Assert.Contains(errors, e => e.Pointer == "/z" && e.Keyword == "dependencies" && e.Message.Contains("missing"));
        Assert.Contains(errors, e => e.Pointer == "/x" && e.Keyword == "dependencies");
        Assert.DoesNotContain(errors, e => e.Pointer != "/z" && e.Message.Contains("missing"));
    }

    [Fact]
    public void DepthLimitAndCyclesDoNotReportUserValues()
    {
        static string Nested(int depth) => new string('[', depth) + "0" + new string(']', depth);
        Assert.Empty(Validate(Nested(64), "true"));
        Assert.Equal("json", Assert.Single(Validate(Nested(65), "true")).Keyword);
        var cycle = new Dictionary<string, object>();
        cycle["private-key"] = cycle;
        var error = Assert.Single(Validate(cycle, "{}"));
        Assert.Equal("json", error.Keyword);
        Assert.DoesNotContain("private-key", error.Message);
        Assert.Equal("json", Assert.Single(Validate(new Dictionary<string, double> { ["amount"] = double.NaN }, "{}")).Keyword);
    }

    [Fact]
    public void RejectsWrongInputTypes()
    {
        Assert.Throws<ArgumentNullException>(() => Validate(null!, "{}"));
        Assert.Throws<ArgumentNullException>(() => Validate("{}", null!));
        Assert.Throws<ArgumentException>(() => Validate(new object(), "{}"));
        Assert.Throws<ArgumentException>(() => Validate(new Dictionary<int, object>(), "{}"));
        Assert.Throws<ArgumentException>(() => Validate(new Hashtable { [0] = 1 }, "{}"));
    }

    [Theory]
    [InlineData("{}","true")]
    [InlineData("123", """{"type":"integer"}""")]
    [InlineData("1", """{"anyOf":[{"type":"string"},{"type":"number"}]}""")]
    [InlineData("1", """{"oneOf":[{"type":"string"},{"type":"number"}]}""")]
    [InlineData("1", """{"if":{"type":"string"},"then":false,"else":true}""")]
    [InlineData(""" "bad address" """, """{"format":"email"}""")]
    [InlineData("""{"next":{}}""", """{"properties":{"next":{"$ref":"#"}}}""")]
    public void SuccessfulBranchesAreClean(string input, string schema) => Assert.Empty(Validate(input, schema));

    [Theory]
    [InlineData("false", "false")]
    [InlineData("""{"minimum":2}""", "minimum")]
    [InlineData("""{"type":["string","boolean"]}""", "type")]
    [InlineData("""{"oneOf":[{"type":"integer"},{"type":"number"}]}""", "oneOf")]
    [InlineData("""{"anyOf":[{"type":"object"},{"type":"null"}]}""", "anyOf")]
    [InlineData("""{"not":{"const":1}}""", "not")]
    [InlineData("""{"enum":[2,3]}""", "enum")]
    [InlineData("""{"const":3}""", "const")]
    public void RootFailuresHaveAnEmptyPointer(string schema, string keyword)
    {
        var error = Assert.Single(Validate("1", schema));
        Assert.Equal("", error.Pointer);
        Assert.Equal(keyword, error.Keyword);
    }

    [Fact]
    public void KeepsIndependentErrorsOnOneValueAndOnlyTheActiveBranches()
    {
        var errors = Validate("""{"amount":3}""", """
            {
              "properties": {"amount":{"minimum":4,"multipleOf":2}},
              "anyOf":[{"required":["no"]},{"required":["amount"]}],
              "if":{"required":["missing"]},"then":{"required":["unused"]},"else":{"required":["needed"]}
            }
            """);
        Assert.Equal(["minimum", "multipleOf"], errors.Where(e => e.Pointer == "/amount").Select(e => e.Keyword));
        Assert.Contains(errors, e => e.Pointer == "/needed" && e.Keyword == "required");
        Assert.DoesNotContain(errors, e => e.Pointer is "/missing" or "/no" or "/unused");
    }

    [Theory]
    [InlineData("""{"$schema":"http://json-schema.org/draft-04/schema#","minimum":1,"exclusiveMinimum":true}""","1","2")]
    [InlineData("""{"$schema":"http://json-schema.org/draft-06/schema#","exclusiveMinimum":1}""","1","2")]
    [InlineData("""{"$schema":"http://json-schema.org/draft-07/schema","if":{"type":"number"},"then":false}""","1","null")]
    [InlineData("""{"$schema":"https://json-schema.org/draft/2019-09/schema","dependentRequired":{"x":["y"]}}""",
        """{"x":0}""", """{"x":0,"y":1}""")]
    [InlineData("""{"$schema":"https://json-schema.org/draft/2020-12/schema","prefixItems":[{"type":"string"}],"items":false}""",
        """["a",2]""","""["a"]""")]
    [InlineData("""{"items":[{"type":"integer"}],"additionalItems":false}""","[1,2]","[1]")]
    public void UsesTheDeclaredDialectOrDefaultsToSeven(string schema, string invalid, string valid)
    {
        Assert.NotEmpty(Validate(invalid, schema));
        Assert.Empty(Validate(valid, schema));
    }

    [Theory]
    [InlineData("")]
    [InlineData("3")]
    [InlineData("{")]
    [InlineData("""{"type":"integer","type":"number"}""")]
    [InlineData("""{"type":"object",}""")]
    [InlineData("""{"type":"not-a-type"}""")]
    [InlineData("""{"properties":{"x":{"maxLength":-1}}}""")]
    [InlineData("""{"required":"private"}""")]
    [InlineData("""{"required":["name","name"]}""")]
    [InlineData("""{"$schema":null}""")]
    [InlineData("""{"$schema":"\uD800"}""")]
    [InlineData("""{"$schema":"https://example.invalid/private"}""")]
    [InlineData("""{"$schema":"http://json-schema.org/draft-04/schema#","exclusiveMinimum":5}""")]
    [InlineData("""{"pattern":"[private"}""")]
    [InlineData("""{"$ref":"#/missing"}""")]
    [InlineData("""{"$ref":"https://example.invalid/private"}""")]
    [InlineData("""{"properties":{"x":{"$ref":"file:///private/missing.json"}}}""")]
    public void InvalidSchemaOrUnresolvedReferenceIsASetupError(string schema)
    {
        var error = Assert.Throws<ArgumentException>(() => Validate("{}", schema));
        Assert.Equal("schema", error.ParamName);
        Assert.DoesNotContain("private", error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void DistinguishesUserPropertyNamesFromBooleanSchemaKeywords()
    {
        var errors = Validate("""{"items":1,"additionalProperties":2,"properties":[3]}""", """
            {"properties":{"items":false,"additionalProperties":false,"properties":{"items":false}}}
            """);
        Assert.Equal([("/additionalProperties", "false"), ("/items", "false"), ("/properties/0", "items")],
            errors.Select(e => (e.Pointer, e.Keyword)));
    }

    [Fact]
    public void UnevaluatedMembersReportOnlyTheRejectedPropertiesAndElements()
    {
        var errors = Validate("""{"list":[0,1,2],"x":3}""", """
            {
              "$schema":"https://json-schema.org/draft/2020-12/schema",
              "properties":{"list":{"prefixItems":[true],"unevaluatedItems":false}},
              "unevaluatedProperties":false
            }
            """);
        Assert.Equal(["/list/1", "/list/2", "/x"], errors.Select(e => e.Pointer));
    }

    [Fact]
    public void MessagesLeaveOutUserValuesAndPermittedLiterals()
    {
        var errors = Validate(""" "private-value" """, """
            {"const":"private-constant","enum":["private-enum"],"pattern":"^private-pattern","maxLength":2}
            """);
        Assert.Equal(["const","enum","maxLength","pattern"], errors.Select(e => e.Keyword));
        Assert.DoesNotContain("private", JsonSerializer.Serialize(errors));
    }

    [Fact]
    public void ConcurrentSchemasWithTheSameIdNeverShareDefinitions()
    {
        Parallel.For(0, 100, i =>
        {
            string schema = $$"""{"$id":"https://example.invalid/order","const":{{i}}}""";
            Assert.Empty(Validate(JsonSerializer.Serialize(i), schema));
            Assert.Equal("const", Assert.Single(Validate("-1", schema)).Keyword);
        });
    }
}
