using System.Text.Json;
using System.Text.RegularExpressions;
using Corvus.Text.Json.RuntimeEvaluator;
using Results = Corvus.Text.Json.JsonSchemaResultsCollector;
using Level = Corvus.Text.Json.JsonSchemaResultsLevel;
using Dialect = Corvus.Text.Json.RuntimeEvaluator.JsonSchemaDialect;

namespace Super.Json.Activities;

// Keep the engine independent of the workflow host. Only the five embedded
// meta-schemas are shared. Never cache or key user-provided documents by $id.
internal static class SchemaEngine
{
    private sealed class Draft(Dialect dialect, string uri)
    {
        private readonly Lazy<JsonSchemaEvaluator> _meta = new(() =>
            JsonSchemaEvaluator.CompileFromUri(uri, Options(dialect)));

        internal JsonSchemaEvaluator Compile(string schema)
        {
            if (!_meta.Value.Evaluate(schema)) throw InvalidSchema();
            return JsonSchemaEvaluator.Compile(schema, Options(dialect));
        }
    }

    private const string DefaultDraft = "http://json-schema.org/draft-07/schema";
    private static readonly Dictionary<string, Draft> Drafts = new(StringComparer.Ordinal)
    {
        ["http://json-schema.org/draft-04/schema"] = new(Dialect.Draft4, "http://json-schema.org/draft-04/schema#"),
        ["http://json-schema.org/draft-06/schema"] = new(Dialect.Draft6, "http://json-schema.org/draft-06/schema#"),
        [DefaultDraft] = new(Dialect.Draft7, DefaultDraft + "#"),
        ["https://json-schema.org/draft/2019-09/schema"] = new(Dialect.Draft201909, "https://json-schema.org/draft/2019-09/schema"),
        ["https://json-schema.org/draft/2020-12/schema"] = new(Dialect.Draft202012, "https://json-schema.org/draft/2020-12/schema")
    };

    private static JsonSchemaEvaluatorOptions Options(Dialect dialect) => new()
    {
        DefaultDialect = dialect,
        CodeGeneration = JsonSchemaCodeGeneration.Disabled,
        DocumentResolver = null,
        FallbackDocumentResolver = null,
        CompileRegularExpressions = false,
        RegexMatchTimeout = TimeSpan.FromMilliseconds(250),
        AssertContent = false,
        AssertFormat = false,
        MaxDepth = 64
    };

    internal static JsonDocument Parse(string text)
    {
        try
        {
            // JsonDocument defers decoding escaped UTF-16. Force it before the
            // evaluator can turn an unpaired surrogate into a misleading result.
            if (text.Contains("\\u", StringComparison.Ordinal))
            {
                var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(text));
                while (reader.Read())
                    if (reader.ValueIsEscaped && reader.TokenType is JsonTokenType.PropertyName or JsonTokenType.String)
                        _ = reader.GetString();
            }
            return JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64, AllowDuplicateProperties = false });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw new JsonException();
        }
    }

    internal static JsonSchemaEvaluator Compile(string schema)
    {
        try
        {
            using var document = Parse(schema);
            var root = document.RootElement;
            var id = DefaultDraft;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("$schema"u8, out var declaration))
            {
                if (declaration.ValueKind != JsonValueKind.String) throw InvalidSchema();
                id = declaration.GetString()!;
                if (id.EndsWith('#')) id = id[..^1];
            }
            if (!Drafts.TryGetValue(id, out var draft))
                throw new ArgumentException("Expected $schema to name draft 4, 6, 7, 2019-09 or 2020-12.", nameof(schema));
            return draft.Compile(schema);
        }
        catch (Exception ex) when (ex is JsonException or Corvus.Text.Json.JsonException or
            JsonSchemaCompilationException or JsonSchemaEvaluationException or RegexParseException or FormatException)
        {
            // Diagnostics may quote schema literals, document names or reference URLs.
            throw InvalidSchema();
        }
    }

    private static ArgumentException InvalidSchema() =>
        new("Invalid JSON Schema. Check the draft, keyword types, patterns and local references.", "schema");

    internal static JsonValidationError[] Check(JsonSchemaEvaluator evaluator, string json)
    {
        using var results = Results.Create(Level.Detailed);
        try
        {
            if (evaluator.Evaluate(json, results)) return [];
        }
        catch (Exception ex) when (ex is JsonSchemaEvaluationException or RegexMatchTimeoutException)
        {
            throw new InvalidOperationException("JSON Schema evaluation could not complete within the recursion or pattern limits.");
        }

        var errors = new List<JsonValidationError>();
        (string Path, string Pointer)? failedSubschema = null;
        foreach (var item in results.EnumerateResults())
        {
            if (item.IsMatch) continue;
            var detail = item.GetMessageText();
            // The pinned collector adds a summary for each failed parent. Keep the
            // actual assertions, including one entry per absent required property.
            string path = item.GetEvaluationLocationText();
            string pointer = item.GetDocumentEvaluationLocationText();
            if (detail == "The value was expected to match the subschema.")
            {
                failedSubschema = (path, pointer);
                continue;
            }
            string keyword = path[(path.LastIndexOf('/') + 1)..];
            if (detail.Length == 0)
            {
                keyword = BooleanKeyword(path, keyword);
                // The collector also emits a summary against the container
                // for unevaluated*, without a matching child subschema failure.
                if (keyword is "unevaluatedItems" or "unevaluatedProperties" && failedSubschema != (path, pointer)) continue;
            }
            failedSubschema = null;
            errors.Add(new(pointer, keyword, Describe(keyword, detail)));
        }
        if (errors.Count == 0) errors.Add(new("", "schema", "The document does not satisfy the schema."));
        return errors.OrderBy(error => error.Pointer, StringComparer.Ordinal)
            .ThenBy(error => error.Keyword, StringComparer.Ordinal).ToArray();
    }

    private static string BooleanKeyword(string path, string keyword)
    {
        if (keyword is not ("additionalProperties" or "unevaluatedProperties" or "items" or
            "additionalItems" or "unevaluatedItems")) return "false";
        // In /properties/items the last token is a member name. A property
        // itself named "properties" must not hide a subsequent real keyword.
        var tokens = path.Split('/');
        for (int i = 1; i < tokens.Length - 1; i++)
        {
            if (tokens[i] is "properties" or "patternProperties" or "dependentSchemas" or "dependencies")
                if (++i == tokens.Length - 1) return "false";
        }
        return keyword;
    }

    // Only numeric bounds and schema-defined type names are copied from engine
    // messages. Avoid echoing submitted data, patterns or allowed literals.
    private static string Describe(string keyword, string detail) => keyword switch
    {
        "type" or "minLength" or "maxLength" or "minimum" or "maximum" or "exclusiveMinimum" or
        "exclusiveMaximum" or "minItems" or "maxItems" or "minProperties" or "maxProperties" or "multipleOf" => detail,
        "required" or "dependentRequired" => "A required property is missing.",
        "dependencies" when detail.StartsWith("Required property not present", StringComparison.Ordinal) =>
            "A dependent property is missing.",
        "dependencies" or "dependentSchemas" => "This property requires the object to satisfy another schema.",
        "propertyNames" => "A property name does not meet the schema's requirements.",
        "additionalProperties" or "unevaluatedProperties" => "This property is not allowed.",
        "items" or "additionalItems" or "unevaluatedItems" => "This array item is not allowed.",
        "enum" or "const" => "The value is outside the permitted set.",
        "pattern" => "The text does not match the required pattern.",
        "uniqueItems" => "The array must contain unique items.",
        "anyOf" => "The value must match at least one alternative.",
        "oneOf" => "The value must match exactly one alternative.",
        "allOf" => "The value must match all listed schemas.",
        "not" or "false" => "This value is not permitted.",
        "contains" => "The array does not contain the required number of matching items.",
        _ => "The value does not satisfy this schema rule."
    };
}
