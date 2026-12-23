using System.Globalization;
using System.Numerics;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

// JMESPath as described on https://jmespath.org/specification.html, without extensions. docs/json-activities.md
// explains why this is not a library.
//
// A value is null for a JSON null, a token of the document or of a literal, or a list or dictionary that the expression
// creates. Lists and dictionaries only refer to other values. Nothing is copied before the result is known.
internal static partial class JmesPathEngine
{
    // Repeating [@,@][] doubles a list each time, and join('', [@,@]) a text. Tests use lower limits.
    internal const int MaxItems = 10_000_000;
    internal const int MaxText = 100_000_000;

    /// <summary>
    /// Parses an expression. A FormatException describes a mistake in the expression, or in the returned
    /// function a document that does not fit. Its message never contains a value of the document.
    /// </summary>
    internal static Func<JToken, JToken> Parse(string expression, int maxItems = MaxItems, int maxText = MaxText)
    {
        var root = new Parser(Scan(expression)).Run();
        return document => ToResult(root.Evaluate(Plain(document), new(maxItems, maxText)), new(maxItems, maxText));
    }

    /// <summary>Limits all steps of one evaluation together. The copy of the result has a budget of its own.</summary>
    private sealed class Budget(int maxItems, int maxText)
    {
        private long _items;
        private long _text;

        /// <summary>Counts items that an expression is applied to and entries of a new list or object.</summary>
        internal void Take(long items)
        {
            Check(items);
            _items += items;
        }

        /// <summary>Stops a list that gets too long while it grows.</summary>
        internal void Check(long items)
        {
            if (_items + items > maxItems) throw new FormatException($"The expression processes or creates more than {maxItems} values.");
        }

        /// <summary>Creates a list and counts its entries.</summary>
        internal List<object?> Collect(IEnumerable<object?> items)
        {
            var list = items.ToList();
            Take(list.Count);
            return list;
        }

        /// <summary>Counts the characters of a new text.</summary>
        internal void TakeText(long characters)
        {
            if ((_text += characters) > maxText) throw TooMuchText();
        }

        /// <summary>Writes a value as JSON text and counts its characters.</summary>
        internal string Write(JToken token)
        {
            try
            {
                var text = JsonText.FromToken(token, (int)(maxText - _text));
                TakeText(text.Length);
                return text;
            }
            catch (ArgumentOutOfRangeException) { throw TooMuchText(); }
        }

        private FormatException TooMuchText() => new($"The expression creates more than {maxText} characters of text.");
    }

    private static object? Plain(JToken token) => token.Type == JTokenType.Null ? null : token;

    // A part of the document costs nothing yet, but the caller copies it.
    private static JToken ToResult(object? value, Budget budget)
    {
        if (value is not JContainer part) return ToToken(value, budget);
        budget.Take(JsonInput.Measure(part).Values);
        return part;
    }

    // Returns a part of the document as is. Everything inside a new list or object is a copy.
    private static JToken ToToken(object? value, Budget budget)
    {
        return Copy(value, 0);

        JToken Copy(object? item, int depth)
        {
            budget.Take(depth != 0 && item is JContainer part ? JsonInput.Measure(part).Values : 1);
            if (item is null) return JValue.CreateNull();
            if (item is JToken token) return depth == 0 ? token : token.DeepClone();
            if (depth == JsonInput.MaxDepth) throw new FormatException($"The result has more than {JsonInput.MaxDepth} levels.");
            if (item is List<object?> list)
            {
                var array = new JArray();
                foreach (var entry in list) array.Add(Copy(entry, depth + 1));
                return array;
            }
            var map = new JObject();
            foreach (var (name, member) in (Dictionary<string, object?>)item) map.Add(name, Copy(member, depth + 1));
            return map;
        }
    }

    private static int? Length(object? value) => value switch { List<object?> list => list.Count, JArray array => array.Count, _ => null };

    private static object? At(object array, long index) =>
        array is List<object?> list ? list[(int)index] : Plain(((JArray)array)[(int)index]);

    /// <summary>The items of an array, or null for every other value.</summary>
    private static List<object?>? Items(object? value) =>
        value is JArray array ? array.Select(Plain).ToList() : value as List<object?>;

    /// <summary>The members of an object, or null for every other value.</summary>
    private static IEnumerable<KeyValuePair<string, object?>>? Members(object? value) => value is JObject map
        ? map.Properties().Select(member => KeyValuePair.Create(member.Name, Plain(member.Value))) : value as Dictionary<string, object?>;

    // 0 is true. Null, false and everything that is empty are false.
    private static bool IsTrue(object? value) => value switch
    {
        null => false,
        JValue { Value: bool flag } => flag,
        JValue { Value: string text } => text.Length != 0,
        JContainer container => container.Count != 0,
        List<object?> list => list.Count != 0,
        Dictionary<string, object?> map => map.Count != 0,
        _ => true
    };

    private static bool IsNumber(object? value) => value is JValue { Type: JTokenType.Integer or JTokenType.Float };

    // Compares like Compare JSON. The notation of a number does not matter.
    private static bool AreEqual(object? left, object? right, Budget budget)
    {
        if (left is null || right is null) return left is null && right is null;
        if (left is JValue first && right is JValue second) return JsonScalar.AreEqual(first, second);
        return left is not JValue && right is not JValue && JsonComparer.AreEqual(ToToken(left, budget), ToToken(right, budget));
    }

    /// <summary>Compares two numbers or two texts. Other values have no order.</summary>
    private static int? Order(object? left, object? right)
    {
        if (left is not JValue first || right is not JValue second) return null;
        if (first.Value is string a && second.Value is string b) return CompareText(a, b);
        if (!IsNumber(first) || !IsNumber(second)) return null;
        if (first.Value is long x && second.Value is long y) return x.CompareTo(y);
        // Two large whole numbers can round to the same double, and so can two decimals.
        if (Whole(first) is { } m && Whole(second) is { } n) return m.CompareTo(n);
        return first.Value is decimal || second.Value is decimal ? JsonScalar.CompareNotation(first, second)
            : ToDouble(first).CompareTo(ToDouble(second));
    }

    // By code point. An ordinary ordinal comparison puts emoji before U+E000 to U+FFFF.
    private static int CompareText(string left, string right)
    {
        for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            if (left[i] != right[i]) return Rank(left[i]) - Rank(right[i]);
        }
        return left.Length - right.Length;

        static int Rank(char c) => char.IsSurrogate(c) ? c + 0x10000 : c;
    }

    private static BigInteger? Whole(JValue number) => number.Value switch
    {
        double value => value == Math.Floor(value) ? new BigInteger(value) : null,
        float value => value == MathF.Floor(value) ? new BigInteger(value) : null,
        decimal value => value == decimal.Truncate(value) ? new BigInteger(value) : null,
        _ => JsonScalar.ToBigInteger(number.Value!)
    };

    // The conversion of BigInteger to Double cuts digits off instead of rounding.
    private static double ToDouble(JValue number) => number.Value switch
    {
        BigInteger value => double.Parse(value.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
        double or float => JsonScalar.ToDouble(number.Value),
        _ => Convert.ToDouble(number.Value, CultureInfo.InvariantCulture)
    };

    private static JValue ToNumber(BigInteger value) =>
        value >= long.MinValue && value <= long.MaxValue ? new JValue((long)value) : new JValue((object)value);

    // 2 instead of 2.0. A double can have more digits than it knows, so 1e300 stays.
    private static JValue ToNumber(double value) =>
        value == Math.Floor(value) && Math.Abs(value) < 1e15 ? new JValue((long)value) : new JValue(value);
}
