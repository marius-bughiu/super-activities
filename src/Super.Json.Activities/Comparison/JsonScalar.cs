using System.Globalization;
using System.Numerics;
using System.Text;
using Newtonsoft.Json.Linq;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace Super.Json.Activities;

// Gives equal values one text, whatever .NET type a token holds.
internal static class JsonScalar
{
    internal static bool AreEqual(JValue left, JValue right) =>
        left.Value is long a && right.Value is long b ? a == b
            : left.Value is string first && right.Value is string second ? first == second
            : Text(left) == Text(right);

    /// <summary>Text of a tree with sorted members and sorted array items, without the ignored parts.</summary>
    internal static string Canonical(JToken token, HashSet<JToken> ignored)
    {
        var text = new StringBuilder();
        Append(text, token, ignored);
        return text.ToString();
    }

    private static void Append(StringBuilder text, JToken token, HashSet<JToken> ignored)
    {
        if (token is JObject map)
        {
            text.Append('{');
            foreach (var member in map.Properties().Where(member => !ignored.Contains(member.Value))
                .OrderBy(member => member.Name, StringComparer.Ordinal))
            {
                text.Append(JsonSerializer.Serialize(member.Name)).Append(':');
                Append(text, member.Value, ignored);
                text.Append(',');
            }
            text.Append('}');
        }
        else if (token is JArray list)
        {
            text.Append('[').AppendJoin(',', list.Where(item => !ignored.Contains(item))
                .Select(item => Canonical(item, ignored)).OrderBy(item => item, StringComparer.Ordinal)).Append(']');
        }
        else text.Append(Text((JValue)token));
    }

    // Strings are quoted, so the text "1" and the number 1 stay different.
    internal static string Text(JValue value) => value.Type switch
    {
        JTokenType.Integer => Whole(value.Value!),
        JTokenType.Float => value.Value is decimal number ? Decimal(number) : Double(ToDouble(value.Value!)),
        JTokenType.Null or JTokenType.Boolean => JsonText.FromToken(value),
        // Deserialize JSON can turn text into dates. Compare the text that Json.NET would write.
        _ => JsonSerializer.Serialize(AsString(value))
    };

    /// <summary>The text inside the quotes of a date, identifier or other value that JSON stores as a string.</summary>
    /// <remarks>Json.NET can store a Char or a null as a String. The null stays null.</remarks>
    internal static string? AsString(JValue value) =>
        value.Value as string ?? JsonSerializer.Deserialize<string>(JsonText.FromToken(value));

    private static string Whole(object value) => ToBigInteger(value).ToString(CultureInfo.InvariantCulture);

    /// <summary>Reads the value of an Integer token, which can have any .NET integer type.</summary>
    internal static BigInteger ToBigInteger(object value) =>
        value is BigInteger big ? big : new BigInteger(Convert.ToDecimal(value, CultureInfo.InvariantCulture));

    // A token made from a Single holds 0.1 as 0.100000001. Read its shortest text instead.
    internal static double ToDouble(object value) => value is float single
        ? double.Parse(single.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
        : (double)value;

    // Avoid rounding a large integer to a double: 9007199254740993 and 9007199254740992.0 differ.
    private static string Double(double number) => number == Math.Floor(number)
        ? new BigInteger(number).ToString(CultureInfo.InvariantCulture)
        : number.ToString("R", CultureInfo.InvariantCulture);

    private static string Decimal(decimal number)
    {
        if (number == decimal.Truncate(number)) return new BigInteger(number).ToString(CultureInfo.InvariantCulture);
        // 0.1 as a decimal equals 0.1 as a double. Keep digits that a double cannot hold.
        var text = number.ToString("0.############################", CultureInfo.InvariantCulture);
        var rounded = double.Parse(text, CultureInfo.InvariantCulture);
        return CompareNotation(new JValue(number), new JValue(rounded)) == 0 ? Double(rounded) : text;
    }

    /// <summary>Compares two numbers by the digits of their text, so 0.1 is the same as a Double and as a Decimal.</summary>
    internal static int CompareNotation(JValue left, JValue right)
    {
        var (first, x) = Notation(left);
        var (second, y) = Notation(right);
        var common = Math.Min(x, y);
        return (first * BigInteger.Pow(10, x - common)).CompareTo(second * BigInteger.Pow(10, y - common));
    }

    // All digits as a whole number and the power of ten that restores the value. 0.25 is 25 and -2.
    private static (BigInteger Digits, int Exponent) Notation(JValue number)
    {
        if (number.Value is not (decimal or double or float)) return (ToBigInteger(number.Value!), 0);
        var text = number.Value is decimal exact ? exact.ToString(CultureInfo.InvariantCulture)
            : ToDouble(number.Value).ToString("R", CultureInfo.InvariantCulture);
        var parts = text.Split('E');
        var exponent = parts.Length == 1 ? 0 : int.Parse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var point = parts[0].IndexOf('.');
        if (point >= 0) exponent -= parts[0].Length - point - 1;
        return (BigInteger.Parse(parts[0].Replace(".", ""), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), exponent);
    }
}
