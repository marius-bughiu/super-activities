using System.Globalization;
using System.Numerics;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

internal static partial class JmesPathEngine
{
    /// <summary>A function of the specification with the number of arguments and the position of the &amp;expression.</summary>
    private sealed record Function(string Name, int Arguments, Func<Arguments, object?> Body, int Expression = -1, bool AcceptsMore = false);

    private static readonly Dictionary<string, Function> Functions = new Function[]
    {
        new("abs", 1, x => Absolute(x.Number(0))),
        new("avg", 1, x => x.Numbers(0) is { Count: > 0 } numbers ? Total(numbers, numbers.Count) : null),
        new("ceil", 1, x => Round(x.Number(0), up: true)),
        new("contains", 2, Contains),
        new("ends_with", 2, x => new JValue(x.Text(0).EndsWith(x.Text(1), StringComparison.Ordinal))),
        new("floor", 1, x => Round(x.Number(0), up: false)),
        new("join", 2, Join),
        new("keys", 1, x => x.Budget.Collect(x.Object(0).Select(member => new JValue(member.Key)))),
        new("length", 1, Count),
        new("map", 2, x => x.List(1).ConvertAll(item => x.Evaluate(0, item)), Expression: 0),
        new("max", 1, x => Extreme(x.Sortable(0), item => item, 1)),
        new("max_by", 2, x => Extreme(x.List(0), x.Key(1), 1), Expression: 1),
        new("merge", 0, Merge, AcceptsMore: true),
        new("min", 1, x => Extreme(x.Sortable(0), item => item, -1)),
        new("min_by", 2, x => Extreme(x.List(0), x.Key(1), -1), Expression: 1),
        new("not_null", 1, x => x.All.FirstOrDefault(value => value is not null), AcceptsMore: true),
        new("reverse", 1, Reverse),
        new("sort", 1, x => x.Budget.Collect(x.Sortable(0).OrderBy(item => item, ByValue))),
        new("sort_by", 2, SortBy, Expression: 1),
        new("starts_with", 2, x => new JValue(x.Text(0).StartsWith(x.Text(1), StringComparison.Ordinal))),
        new("sum", 1, x => Total(x.Numbers(0), 1)),
        new("to_array", 1, x => Length(x[0]) is null ? x.Budget.Collect([x[0]]) : x[0]),
        new("to_number", 1, x => IsNumber(x[0]) ? x[0] : x[0] is JValue { Value: string text } ? ReadNumber(text) : null),
        new("to_string", 1, x => x[0] is JValue { Value: string } ? x[0] : new JValue(x.Budget.Write(ToToken(x[0], x.Budget)))),
        new("type", 1, x => new JValue(TypeOf(x[0]))),
        new("values", 1, x => x.Budget.Collect(x.Object(0).Select(member => member.Value)))
    }.ToDictionary(function => function.Name, StringComparer.Ordinal);

    internal static IEnumerable<string> FunctionNames => Functions.Keys;

    // Finds wrong names and argument counts before the expression runs.
    private static Node Create(string name, Node[] arguments)
    {
        if (!Functions.TryGetValue(name, out var function)) throw new FormatException($"There is no function {name}.");
        if (arguments.Length < function.Arguments || (arguments.Length > function.Arguments && !function.AcceptsMore))
        {
            throw new FormatException(string.Create(CultureInfo.InvariantCulture,
                $"{name} needs {(function.AcceptsMore ? "at least " : "")}{function.Arguments} argument{(function.Arguments == 1 ? "" : "s")}."));
        }
        for (var i = 0; i < arguments.Length; i++)
        {
            if (arguments[i] is Reference == (i == function.Expression)) continue;
            throw new FormatException($"Argument {i + 1} of {name} must {(i == function.Expression ? "" : "not ")}start with &.");
        }
        return new Call(name, function.Body, arguments);
    }

    // The arguments of one call. The errors reach the Robot log, so they name types and never values.
    private sealed class Arguments(string function, object?[] values, Budget budget)
    {
        internal object? this[int index] => values[index];
        internal IReadOnlyList<object?> All => values;
        internal Budget Budget => budget;

        internal JValue Number(int index) => IsNumber(values[index]) ? (JValue)values[index]! : throw Refuse(index, "a number");
        internal string Text(int index) => values[index] is JValue { Value: string text } ? text : throw Refuse(index, "a string");
        internal List<object?> List(int index) => Items(values[index]) ?? throw Refuse(index, "an array");
        internal IEnumerable<KeyValuePair<string, object?>> Object(int index) => Members(values[index]) ?? throw Refuse(index, "an object");

        internal List<object?> Numbers(int index) =>
            Items(values[index]) is { } items && items.All(IsNumber) ? items : throw Refuse(index, "an array of numbers");
        internal IEnumerable<string> Texts(int index) => Items(values[index]) is { } items && items.All(IsText)
            ? items.Select(item => (string)((JValue)item!).Value!) : throw Refuse(index, "an array of strings");
        internal List<object?> Sortable(int index) => Items(values[index]) is { } items && (items.All(IsNumber) || items.All(IsText))
            ? items : throw Refuse(index, "an array of numbers or an array of strings");

        /// <summary>Evaluates an &amp;expression for one item.</summary>
        internal object? Evaluate(int index, object? item)
        {
            budget.Take(1);
            return ((Node)values[index]!).Evaluate(item, budget);
        }

        /// <summary>Evaluates the expression for each item. All results must be numbers or all must be strings.</summary>
        internal Func<object?, object?> Key(int index)
        {
            Predicate<object?>? allowed = null;
            return item =>
            {
                var key = Evaluate(index, item);
                allowed ??= IsNumber(key) ? IsNumber : IsText;
                return allowed(key) ? key : throw new FormatException(
                    $"{function} needs a number for every item or a string for every item. For one item, the expression returned {TypeOf(key)}.");
            };
        }

        internal FormatException Refuse(int index, string expected) => new(
            $"{function} needs {expected} as argument {index + 1}. It received {(TypeOf(values[index]) is "array" ? "an array with other items" : TypeOf(values[index]))}.");

        private static bool IsText(object? value) => value is JValue { Value: string };
    }

    private static readonly IComparer<object?> ByValue = Comparer<object?>.Create((left, right) => Order(left, right)!.Value);

    private static string TypeOf(object? value) => value switch
    {
        null => "null",
        JValue { Type: JTokenType.Boolean } => "boolean",
        JValue when IsNumber(value) => "number",
        JValue => "string",
        JArray or List<object?> => "array",
        _ => "object"
    };

    private static JValue Absolute(JValue number) => number.Value switch
    {
        double value => new JValue(Math.Abs(value)),
        float value => new JValue(Math.Abs(value)),
        decimal value => new JValue(Math.Abs(value)),
        _ => ToNumber(BigInteger.Abs(Whole(number)!.Value))
    };

    private static JValue Round(JValue number, bool up) => number.Value switch
    {
        double or float => ToNumber(up ? Math.Ceiling(ToDouble(number)) : Math.Floor(ToDouble(number))),
        decimal value => ToNumber(new BigInteger(up ? decimal.Ceiling(value) : decimal.Floor(value))),
        _ => number
    };

    // Adds whole numbers of any size exactly and fractions as decimals: 0.1 and 0.2 make 0.3.
    private static JValue Total(List<object?> items, int divisor)
    {
        var numbers = items.ConvertAll(item => (JValue)item!);
        if (numbers.All(number => number.Type == JTokenType.Integer))
        {
            var sum = numbers.Aggregate(BigInteger.Zero, (sum, number) => sum + Whole(number)!.Value);
            if (sum % divisor == 0) return ToNumber(sum / divisor);
        }
        try
        {
            var total = numbers.Sum(ToDecimal) / divisor;
            return numbers.Exists(ExceedsDouble) ? new JValue(total)
                : ToNumber(double.Parse(total.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
        }
        // A number is too large or has too many digits for a decimal.
        catch (OverflowException)
        {
            var values = numbers.ConvertAll(ToDouble);
            var total = values.Sum() / divisor;
            // The average, or large numbers that cancel each other, can fit although an intermediate sum does not.
            if (!double.IsFinite(total)) total = values.Sum(value => value / values.Count) * (values.Count / divisor);
            return double.IsFinite(total) ? ToNumber(total) : throw new FormatException("The total is outside the range of a double.");
        }
    }

    // Whether a whole number or a decimal has more digits than a double can hold.
    private static bool ExceedsDouble(JValue number) =>
        number.Value is not (double or float or long and >= -(1L << 53) and <= 1L << 53) &&
        JsonScalar.CompareNotation(number, new JValue(ToDouble(number))) != 0;

    private static decimal ToDecimal(JValue number)
    {
        if (number.Value is not (double or float)) return number.Value is BigInteger big ? (decimal)big : Convert.ToDecimal(number.Value, CultureInfo.InvariantCulture);
        var value = ToDouble(number);
        var exact = decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
        return (double)exact == value ? exact : throw new OverflowException();
    }

    private static object? ReadNumber(string text)
    {
        if (!JsonConversion.IsNumber(text)) return null;
        try { return JsonInput.Parse(text); }
        // Outside the range of a double.
        catch (FormatException) { return null; }
    }

    private static object? Contains(Arguments x)
    {
        if (x[0] is JValue { Value: string text }) return new JValue(x[1] is JValue { Value: string part } && text.Contains(part, StringComparison.Ordinal));
        var items = Items(x[0]) ?? throw x.Refuse(0, "an array or a string");
        // Converts a new list once and not for every item.
        var value = x[1] is null ? null : ToToken(x[1], x.Budget);
        return new JValue(items.Any(item => AreEqual(item, value, x.Budget)));
    }

    private static object? Join(Arguments x)
    {
        var (separator, texts) = (x.Text(0), x.Texts(1).ToList());
        x.Budget.TakeText(texts.Sum(text => (long)text.Length + separator.Length));
        return new JValue(string.Join(separator, texts));
    }

    private static object? Count(Arguments x) => new JValue(x[0] is JValue { Value: string text } ? text.EnumerateRunes().Count()
        : Length(x[0]) ?? Members(x[0])?.Count() ?? throw x.Refuse(0, "a string, an array or an object"));

    /// <summary>Returns the first item with the largest or smallest key, or null for an empty list.</summary>
    private static object? Extreme(List<object?> items, Func<object?, object?> key, int direction)
    {
        object? best = null, bestKey = null;
        foreach (var item in items)
        {
            var next = key(item);
            if (bestKey is null || Order(next, bestKey) * direction > 0) (best, bestKey) = (item, next);
        }
        return best;
    }

    private static object? SortBy(Arguments x)
    {
        var key = x.Key(1);
        // Reads all keys first. OrderBy would skip the check of a single item.
        var items = x.List(0).ConvertAll(item => (Item: item, Key: key(item)));
        return items.OrderBy(pair => pair.Key, ByValue).Select(pair => pair.Item).ToList();
    }

    private static object? Merge(Arguments x)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (var i = 0; i < x.All.Count; i++)
        {
            foreach (var (name, value) in x.Object(i)) result[name] = value;
        }
        x.Budget.Take(result.Count);
        return result;
    }

    private static object? Reverse(Arguments x)
    {
        if (x[0] is not JValue { Value: string text }) return x.Budget.Collect(Enumerable.Reverse(Items(x[0]) ?? throw x.Refuse(0, "an array or a string")));
        x.Budget.TakeText(text.Length);
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes().Reverse()) result.Append(rune.ToString());
        return new JValue(result.ToString());
    }
}
