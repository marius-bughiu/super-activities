using System.Collections;
using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Super.Activities;

/// <summary>Reads the data of a template and writes its values. Only these types are read, so no code of another type runs by name.</summary>
internal static class TemplateValue
{
    /// <summary>Removes the wrapper of a database null, a row view or a JSON value.</summary>
    internal static object? Unwrap(object? value)
    {
        if (value is DBNull) return null;
        if (value is DataRowView view) return view.Row;
        if (value is JsonValue json) return json.TryGetValue(out JsonElement element) ? Read(element) : json.TryGetValue(out object? content) ? content : value;
        // Newtonsoft.Json comes from the project. A reference would tie this package to one version.
        for (var type = value?.GetType(); type != null; type = type.BaseType)
        {
            if (type.FullName == "Newtonsoft.Json.Linq.JValue") return type.GetProperty("Value")!.GetValue(value) is var inner and not DBNull ? inner : null;
        }
        return value;
    }

    // Numbers get the types that Newtonsoft.Json uses, so both write the same text.
    private static object? Read(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var whole) ? (object)whole : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    internal static bool IsText(object value) => value is string or char or bool;

    internal static bool IsSimple(object value) => IsText(value) || value is Enum or Guid or DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan
        or sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;

    /// <summary>The values of a list, or null if this is not a list.</summary>
    internal static IEnumerable? List(object value) => value switch
    {
        string or DataRow or IDictionary => null,
        DataTable table => table.Rows.Cast<DataRow>().Where(row => row.RowState != DataRowState.Deleted),
        IEnumerable list when TemplateMap.Of(value) is null => list,
        _ => null
    };

    /// <summary>False for a missing value, False, zero, an empty text and an empty list. Null for an object that a template cannot read.</summary>
    internal static bool? IsTrue(object? value) => value switch
    {
        null or false or "" => false,
        double number => number != 0 && !double.IsNaN(number),
        float number => number != 0 && !float.IsNaN(number),
        decimal or sbyte or byte or short or ushort or int or uint or long or ulong => Convert.ToDecimal(value, CultureInfo.InvariantCulture) != 0,
        _ when IsSimple(value) => true,
        _ => List(value) is { } list ? list.Cast<object>().Any() : !TemplateMap.Of(value)?.IsEmpty
    };

    /// <summary>The text that sorts a key, or null for an object that a template cannot read. A date has its full precision and the year first.</summary>
    internal static string? SortText(object key) => Unwrap(key) switch
    {
        null => "",
        // A local date would add the offset of the computer.
        DateTime date => DateTime.SpecifyKind(date, DateTimeKind.Unspecified).ToString("O", CultureInfo.InvariantCulture),
        IFormattable date and (DateTimeOffset or DateOnly or TimeOnly) => date.ToString("O", CultureInfo.InvariantCulture),
        var value => IsSimple(value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : null
    };

    /// <summary>Writes a simple value, or returns what is wrong with its format.</summary>
    internal static string Write(object value, string? format, CultureInfo? culture, out string? mistake)
    {
        mistake = null;
        if (IsText(value))
        {
            if (format != null) mistake = "The value is text or a Boolean, so it cannot have a format. Convert it to a number or date first.";
            return value.ToString()!;
        }
        if (value is DateTime { Kind: not DateTimeKind.Utc } date)
        {
            if (format != null && UsesTimeZone(format))
            {
                mistake = $"The format {ValueText.Describe(format)} needs a time zone, but the date has none. Use a DateTimeOffset.";
                return "";
            }
            // Keep the clock time as it is. The time zone of the Robot would change the text.
            value = DateTime.SpecifyKind(date, DateTimeKind.Unspecified);
        }
        // For a time on the first day of the calendar, .NET writes the offset of the computer even in UTC.
        else if (value is DateTime { Ticks: < TimeSpan.TicksPerDay } time && format is { Length: > 1 } && UsesTimeZone(format)) value = new DateTimeOffset(time);
        // Without a culture, 03/04/2026 would leave open which number is the month.
        if (culture == null) format ??= value switch
        {
            DateTime => "yyyy-MM-dd HH:mm:ss",
            DateTimeOffset => "yyyy-MM-dd HH:mm:ss zzz",
            DateOnly => "yyyy-MM-dd",
            TimeOnly => "HH:mm:ss",
            _ => null
        };
        try { return ((IFormattable)value).ToString(format, culture ?? CultureInfo.InvariantCulture); }
        catch (FormatException)
        {
            mistake = $"The format {ValueText.Describe(format)} does not work for a value of type {value.GetType().Name}.";
            return "";
        }
        catch (ArgumentOutOfRangeException)
        {
            mistake = "The calendar of the culture does not have this date. Use a format such as yyyy-MM-dd without a culture, or leave the date out.";
            return "";
        }
    }

    // The format U converts to UTC and z writes the offset. For a date without a time zone, .NET uses the one of the computer.
    // The formats u, r and R write Z or GMT behind any clock time.
    private static bool UsesTimeZone(string format)
    {
        if (format is "U" or "u" or "R" or "r") return true;
        char quote = '\0';
        for (int i = 0; i < format.Length; i++)
        {
            var character = format[i];
            if (character == '\\') i++;
            else if (quote != '\0') quote = character == quote ? '\0' : quote;
            else if (character is '\'' or '"') quote = character;
            else if (character == 'z') return true;
        }
        return false;
    }

    // Five characters are enough for text and for attributes in quotation marks. A text can become six times as long, so stop behind the limit.
    internal static void Encode(StringBuilder output, string text, int limit)
    {
        foreach (var character in text)
        {
            if (output.Length > limit) return;
            _ = character switch
            {
                '&' => output.Append("&amp;"),
                '<' => output.Append("&lt;"),
                '>' => output.Append("&gt;"),
                '"' => output.Append("&quot;"),
                '\'' => output.Append("&#39;"),
                _ => output.Append(character)
            };
        }
    }
}
