using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

// Expressions come from the workflow author. The limits protect a workflow from hostile documents and from mistakes.
internal static class JsonQuery
{
    internal const int MaxExpressionLength = 4096;
    internal const int MaxMatches = 1_000_000;
    private const int MaxFilters = 64;

    private static readonly JsonSelectSettings Select = new() { RegexMatchTimeout = TimeSpan.FromMilliseconds(250) };

    /// <summary>Returns typed copies of all matches.</summary>
    internal static T[] Run<T>(JToken document, string expression, JsonQueryLanguage language)
    {
        // A JObject from Deserialize JSON holds dates that no text in a query would match.
        document = JsonInput.Plain(document);
        List<JToken> matches;
        if (language == JsonQueryLanguage.JsonPath) matches = JsonPath(document, expression);
        else
        {
            // JMESPath always returns one value. A list is one match per item, unless the caller asked for an array.
            var result = JsonInput.CheckResult(JmesPath(document, expression));
            matches = result.Type == JTokenType.Null ? []
                : result is JArray list && typeof(T) != typeof(JArray) ? [.. list] : [result];
        }
        return matches.Select((match, index) => JsonConversion.To<T>(match, index + 1)).ToArray();
    }

    /// <summary>Returns the matching tokens of the document itself.</summary>
    internal static List<JToken> JsonPath(JToken document, string expression)
    {
        Check(expression);
        if (expression[0] != '$') throw Invalid("JSONPath", "Start with $, for example $.orders[*].id.");
        // Json.NET reads a filter inside a filter recursively. A question mark alone can belong to a text or a regular expression.
        if (Regex.Matches(expression, @"\[\s*\?").Count > MaxFilters)
            throw Invalid("JSONPath", $"It has more than {MaxFilters} filters.");
        var matches = new List<JToken>();
        try
        {
            foreach (var match in document.SelectTokens(expression, Select))
            {
                if (matches.Count == MaxMatches)
                    throw new InvalidOperationException($"The JSONPath expression has more than {MaxMatches} matches.");
                matches.Add(match);
            }
        }
        catch (ArgumentOutOfRangeException) { throw Invalid("JSONPath", "A negative index needs a slice, for example [-1:]."); }
        catch (OverflowException) { throw Invalid("JSONPath", "An index or number is too large."); }
        // < and > convert text to a number. The original message quotes the text.
        catch (FormatException)
        {
            throw new InvalidOperationException("A JSONPath filter compares a number with text in the document that cannot be " +
                "converted to it. A whole number in the filter accepts only whole numbers. Exclude that text or use JMESPath, which skips it.");
        }
        // These errors describe the expression. They do not contain values of the document.
        catch (Exception error) when (error is JsonException or RegexParseException) { throw Invalid("JSONPath", error.Message); }
        catch (RegexMatchTimeoutException)
        {
            throw new InvalidOperationException("A regular expression of the JSONPath filter took longer than 250 ms for one value.");
        }
        return matches;
    }

    /// <summary>Returns the result of the expression. It can share tokens with the document. No result is a JSON null.</summary>
    internal static JToken JmesPath(JToken document, string expression)
    {
        Check(expression);
        Func<JToken, JToken> query;
        try { query = JmesPathEngine.Parse(expression); }
        catch (FormatException error) { throw Invalid("JMESPath", error.Message); }
        try { return query(document); }
        catch (FormatException error)
        {
            throw new InvalidOperationException($"The JMESPath expression cannot be applied to this document. {error.Message}");
        }
    }

    private static void Check(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) throw new ArgumentException("Query needs an expression.", nameof(expression));
        if (expression.Length > MaxExpressionLength)
            throw new ArgumentException($"Query can have at most {MaxExpressionLength} characters.", nameof(expression));
    }

    private static ArgumentException Invalid(string language, string reason) =>
        new($"Query is not a valid {language} expression. {reason}");
}
