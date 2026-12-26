using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Super.Config.Activities.Flags;

/// <summary>
/// The part of JsonLogic and of the operators of flagd that this package supports. A value is null, a bool, a double,
/// a string or an array of values.
/// </summary>
internal sealed class FlagRules(FlagSet flags, string flagKey, IReadOnlyDictionary<string, object?> attributes)
{
    internal const string TargetingKey = "targetingKey";
    private const string FlagKeyName = "$flagd.flagKey";
    // A few short references can stand for a very large rule.
    private const int MaxSteps = 100_000;
    private const int MaxText = 64 * 1024;
    private static readonly HashSet<string> Operators = new(StringComparer.Ordinal)
    {
        "var", "if", "and", "or", "!", "!!", "==", "===", "!=", "!==", "<", "<=", ">", ">=", "in", "cat",
        "starts_with", "ends_with", "sem_ver", "fractional"
    };
    private int _steps;

    /// <summary>Refuses a rule before its first use, so that a flag does not break only for some jobs.</summary>
    internal static void Check(JsonElement rule, IReadOnlyDictionary<string, JsonElement> evaluators) =>
        Check(rule, evaluators, new(StringComparer.Ordinal));

    // A rule can use an evaluator very often. Checking it once is enough.
    private static void Check(JsonElement rule, IReadOnlyDictionary<string, JsonElement>? evaluators, HashSet<string> seen)
    {
        if (rule.ValueKind == JsonValueKind.Array)
            foreach (var item in rule.EnumerateArray()) Check(item, evaluators, seen);
        if (rule.ValueKind != JsonValueKind.Object) return;
        var (name, arguments) = Operation(rule);
        if (name == "$ref")
        {
            if (evaluators is null) throw new FlagException("An evaluator refers to another evaluator.");
            if (arguments.ValueKind != JsonValueKind.String || !evaluators.TryGetValue(arguments.GetString()!, out var shared))
                throw new FlagException("$ref names no evaluator.");
            if (seen.Add(arguments.GetString()!)) Check(shared, null, seen);
            return;
        }
        if (!Operators.Contains(name)) throw new FlagException("The rules use an operator that Super does not support.");
        if (name == "var")
        {
            var path = arguments.ValueKind == JsonValueKind.Array && arguments.GetArrayLength() > 0 ? arguments[0] : arguments;
            if (path.ValueKind != JsonValueKind.String) throw new FlagException("var needs the name of an attribute.");
            if (path.GetString()!.StartsWith("$flagd", StringComparison.Ordinal) && path.GetString() != FlagKeyName)
                throw new FlagException("Super supports only $flagd.flagKey of the attributes of flagd.");
        }
        Check(arguments, evaluators, seen);
    }

    private static (string Name, JsonElement Arguments) Operation(JsonElement rule)
    {
        using var members = rule.EnumerateObject();
        if (!members.MoveNext()) throw new FlagException("The rules contain an empty object.");
        var result = members.Current;
        if (members.MoveNext()) throw new FlagException("An object in the rules has more than one operator.");
        return (result.Name, result.Value);
    }

    internal object? Evaluate(JsonElement rule)
    {
        if (++_steps > MaxSteps) throw new FlagException("The rules take too many steps.");
        switch (rule.ValueKind)
        {
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.Number: return rule.GetDouble();
            case JsonValueKind.String: return rule.GetString();
            case JsonValueKind.Array: return rule.EnumerateArray().Select(Evaluate).ToArray();
            case JsonValueKind.Object: break;
            default: return null;
        }
        var (name, input) = Operation(rule);
        if (name == "$ref") return Evaluate(flags.Evaluator(input.GetString()!));
        // JsonLogic lets an operator with one argument omit the array.
        var arguments = input.ValueKind == JsonValueKind.Array ? input.EnumerateArray().ToArray() : [input];
        switch (name)
        {
            case "var": return Attribute(arguments);
            case "if": return If(arguments);
            case "and" or "or": return Combine(arguments, stopAt: name == "or");
        }

        object?[] values = Array.ConvertAll(arguments, Evaluate);
        object? first = values.ElementAtOrDefault(0), second = values.ElementAtOrDefault(1);
        return name switch
        {
            "!" => !IsTrue(first),
            "!!" => IsTrue(first),
            "==" => LooselyEqual(first, second),
            "!=" => !LooselyEqual(first, second),
            "===" => StrictlyEqual(first, second),
            "!==" => !StrictlyEqual(first, second),
            "<" or "<=" or ">" or ">=" => InOrder(name, values),
            "in" => Contains(second, first),
            "cat" => Join(values),
            "starts_with" => first is string text && second is string start ? text.StartsWith(start, StringComparison.Ordinal) : null,
            "ends_with" => first is string text && second is string end ? text.EndsWith(end, StringComparison.Ordinal) : null,
            "sem_ver" => values.Length == 3 ? VersionRule.Compare(first, second as string, values[2]) : null,
            _ => Fractional(values)
        };
    }

    private object? Attribute(JsonElement[] arguments)
    {
        string name = arguments[0].GetString()!;
        if (name == FlagKeyName) return flagKey;
        return attributes.GetValueOrDefault(name) ?? (arguments.Length > 1 ? Evaluate(arguments[1]) : null);
    }

    private object? If(JsonElement[] arguments)
    {
        int index = 0;
        for (; index + 1 < arguments.Length; index += 2)
            if (IsTrue(Evaluate(arguments[index]))) return Evaluate(arguments[index + 1]);
        return index < arguments.Length ? Evaluate(arguments[index]) : null;
    }

    private object? Combine(JsonElement[] arguments, bool stopAt)
    {
        object? result = null;
        foreach (var argument in arguments)
            if (IsTrue(result = Evaluate(argument)) == stopAt) break;
        return result;
    }

    private static bool IsTrue(object? value) => value switch
    {
        null => false,
        bool flag => flag,
        double number => number != 0 && !double.IsNaN(number),
        string text => text.Length > 0,
        object?[] list => list.Length > 0,
        _ => true
    };

    private static bool StrictlyEqual(object? left, object? right) => left is not object?[] && Equals(left, right);

    private static bool LooselyEqual(object? left, object? right)
    {
        if (left is null || right is null) return left is null && right is null;
        if (left is object?[] || right is object?[]) return false;
        return left is string && right is string ? Equals(left, right) : Number(left) == Number(right);
    }

    private static double Number(object? value) => value switch
    {
        bool flag => flag ? 1 : 0,
        double number => number,
        string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) => number,
        // JavaScript takes a missing value and an empty text for zero. They would then pass a rule such as "less than 5".
        _ => double.NaN
    };

    // Three values ask whether the second one lies between the others.
    private static bool InOrder(string name, object?[] values)
    {
        if (values.Length < 2) return false;
        for (int i = 1; i < Math.Min(values.Length, 3); i++)
        {
            object? left = values[i - 1], right = values[i];
            var (a, b) = left is string x && right is string y ? (string.CompareOrdinal(x, y), 0d) : (Number(left), Number(right));
            if (!(name switch { "<" => a < b, "<=" => a <= b, ">" => a > b, _ => a >= b })) return false;
        }
        return true;
    }

    private static bool Contains(object? list, object? item) => list switch
    {
        string text => item is string or double or bool && text.Contains(Text(item), StringComparison.Ordinal),
        object?[] items => items.Any(candidate => StrictlyEqual(candidate, item)),
        _ => false
    };

    private static string Join(object?[] values)
    {
        var result = new StringBuilder();
        foreach (object? value in values)
        {
            result.Append(Text(value));
            if (result.Length > MaxText) throw new FlagException("The rules build a text that is too long.");
        }
        return result.ToString();
    }

    internal static string Text(object? value) => value switch
    {
        null or object?[] => "",
        bool flag => flag ? "true" : "false",
        double number => Digits(number),
        _ => (string)value
    };

    // The same text as in JavaScript, because the bucket of a text depends on it. .NET uses the exponent for more numbers.
    private static string Digits(double number)
    {
        string text = number.ToString("R", CultureInfo.InvariantCulture);
        return Math.Abs(number) switch
        {
            0 => "0",
            >= 0.000001 and < 1e21 => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            _ => text.Replace("E-0", "e-", StringComparison.Ordinal).Replace('E', 'e')
        };
    }

    // flagd changed its buckets in version 0.18. These are the ones since then.
    private object? Fractional(object?[] values)
    {
        byte[]? key;
        IEnumerable<object?> shares = values;
        if (values.ElementAtOrDefault(0) is object?[])
            key = attributes.GetValueOrDefault(TargetingKey) is string { Length: > 0 } text ? Buckets.Encode(flagKey, text) : null;
        else
        {
            key = values.Length == 0 ? null : Buckets.Encode(values[0]);
            shares = values.Skip(1);
        }
        if (key is null) return null;

        var variants = new List<(object? Variant, long End)>();
        long total = 0;
        foreach (object? share in shares)
        {
            if (share is not object?[] { Length: > 0 } pair || pair[0] is object?[]) return null;
            object? weight = pair.Length > 1 ? pair[1] ?? 1d : 1d;
            if (weight is not double number || number != Math.Truncate(number) || number > int.MaxValue) return null;
            total += (long)Math.Max(number, 0);
            variants.Add((pair[0], total));
        }
        if (total is 0 or > int.MaxValue) return null;
        long bucket = (long)(((ulong)Buckets.Hash(key) * (ulong)total) >> 32);
        return variants.First(item => bucket < item.End).Variant;
    }
}
