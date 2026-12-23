using System.Activities;
using System.ComponentModel;

namespace Super.Json.Activities;

/// <summary>Language of a query.</summary>
public enum JsonQueryLanguage
{
    /// <summary>JSONPath as implemented by Json.NET, for example $.orders[?(@.open == true)].id.</summary>
    JsonPath,
    /// <summary>JMESPath with its standard functions, for example orders[?open].id.</summary>
    JmesPath
}

/// <summary>Reads one or more typed values from a JSON document.</summary>
/// <typeparam name="T">Type of each value. Use JToken, JObject or JArray to keep JSON.</typeparam>
[DisplayName("Query JSON")]
[Description("Reads one typed value or a list from JSON with a JSONPath or JMESPath expression.")]
public sealed class QueryJson<T> : CodeActivity
{
    internal const string DocumentDescription = "JSON text, a JToken such as a JObject, or a string-keyed dictionary. It is not changed.";
    internal const string QueryDescription = "Trusted expression in the selected language, up to 4096 characters. JSONPath starts with $.";
    internal const string LanguageDescription = "JSONPath selects values by position in the document. JMESPath can also filter, reshape, sort and count them.";
    internal const string ThrowOnMissingDescription = "Raise an error if nothing matches. Off by default.";
    internal const string ValueDescription = "First match. The default of the type, such as Nothing or 0, if nothing matches.";
    internal const string ValuesDescription = "All matches in order. Empty if nothing matches.";
    internal const string FoundDescription = "True if at least one value matches. A matching JSON null counts as found in JSONPath.";

    /// <summary>Creates a JSONPath query.</summary>
    // The runtime default for a generic activity includes the type argument.
    public QueryJson() => DisplayName = "Query JSON";

    /// <summary>JSON text, a token or a dictionary.</summary>
    [RequiredArgument, Description(DocumentDescription)]
    public InArgument<object> Document { get; set; } = new();

    /// <summary>JSONPath or JMESPath expression.</summary>
    [RequiredArgument, Description(QueryDescription)]
    public InArgument<string> Query { get; set; } = new();

    /// <summary>Query language. Defaults to JSONPath.</summary>
    [Description(LanguageDescription)]
    public JsonQueryLanguage Language { get; set; } = JsonQueryLanguage.JsonPath;

    /// <summary>Raise an error without a match. Defaults to false.</summary>
    [Description(ThrowOnMissingDescription)]
    public InArgument<bool> ThrowOnMissing { get; set; } = false;

    /// <summary>First match, or the default of <typeparamref name="T"/>.</summary>
    [Description(ValueDescription)]
    public OutArgument<T> Value { get; set; } = new();

    /// <summary>All matches.</summary>
    [Description(ValuesDescription)]
    public OutArgument<T[]> Values { get; set; } = new();

    /// <summary>Whether the query has a match.</summary>
    [Description(FoundDescription)]
    public OutArgument<bool> Found { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var values = JsonQuery.Run<T>(JsonInput.Read(Document.Get(context), nameof(Document)), Query.Get(context), Language);
        if (values.Length == 0 && ThrowOnMissing.Get(context))
            throw new InvalidOperationException("The query has no match in the document.");
        Value.Set(context, values.Length == 0 ? default! : values[0]);
        Values.Set(context, values);
        Found.Set(context, values.Length != 0);
    }
}
