using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

internal static partial class JmesPathEngine
{
    // The parser limits how deep nodes contain each other. Chains such as a.b.c or a || b || c are loops, so that a long
    // expression cannot exhaust the stack.
    private abstract class Node
    {
        internal abstract object? Evaluate(object? current, Budget budget);
    }

    private sealed class Current : Node
    {
        internal static readonly Current Instance = new();
        internal override object? Evaluate(object? current, Budget budget) => current;
    }

    private sealed class Literal(object? value) : Node
    {
        internal override object? Evaluate(object? current, Budget budget) => value;
    }

    private sealed class Member(string name) : Node
    {
        internal override object? Evaluate(object? current, Budget budget) => current switch
        {
            JObject map => map.TryGetValue(name, out var value) ? Plain(value) : null,
            Dictionary<string, object?> map => map.GetValueOrDefault(name),
            _ => null
        };
    }

    private sealed class Index(long position) : Node
    {
        internal override object? Evaluate(object? current, Budget budget)
        {
            if (Length(current) is not { } count) return null;
            var index = position < 0 ? position + count : position;
            return index >= 0 && index < count ? At(current!, index) : null;
        }
    }

    private sealed class Slice(long? start, long? stop, long step) : Node
    {
        internal override object? Evaluate(object? current, Budget budget)
        {
            if (Length(current) is not { } count) return null;
            // A position outside the array means its nearest end.
            var (first, last) = step > 0 ? (0L, (long)count) : (-1L, count - 1L);
            long Place(long? position, long missing) =>
                position is { } value ? Math.Clamp(value < 0 ? value + count : value, first, last) : missing;
            var (from, to) = step > 0 ? (Place(start, first), Place(stop, last)) : (Place(start, last), Place(stop, first));
            var items = new List<object?>();
            for (var i = from; step > 0 ? i < to : i > to; i += step) items.Add(At(current!, i));
            return items;
        }
    }

    // a.b[0] | c applies each step to the result of the previous one.
    private sealed class Chain(Node first) : Node
    {
        private readonly List<Node> _steps = [first];

        internal static Node Of(Node left, Node step)
        {
            if (left is Current) return step;
            var chain = left as Chain ?? new Chain(left);
            chain._steps.Add(step);
            return chain;
        }

        internal override object? Evaluate(object? current, Budget budget)
        {
            foreach (var step in _steps) current = step.Evaluate(current, budget);
            return current;
        }
    }

    // Applies the rest of the expression to each item and leaves out null.
    private sealed class Projection(Node rest, Node? condition = null) : Node
    {
        internal override object? Evaluate(object? current, Budget budget)
        {
            if (Items(current) is not { } items) return null;
            // Counts items without a result too, because nested filters could visit them forever. Slices, * and [] do not
            // count their lists. A projection always follows them.
            budget.Take(items.Count);
            var results = new List<object?>();
            foreach (var item in items)
            {
                if ((condition is null || IsTrue(condition.Evaluate(item, budget))) && rest.Evaluate(item, budget) is { } result) results.Add(result);
            }
            return results;
        }
    }

    private sealed class ObjectValues : Node
    {
        internal override object? Evaluate(object? current, Budget budget) => Members(current)?.Select(member => member.Value).ToList();
    }

    private sealed class Flatten : Node
    {
        internal override object? Evaluate(object? current, Budget budget)
        {
            if (Items(current) is not { } items) return null;
            var results = new List<object?>();
            foreach (var item in items)
            {
                if (Items(item) is { } inner) results.AddRange(inner);
                else results.Add(item);
                budget.Check(results.Count);
            }
            return results;
        }
    }

    // || returns the first true value and && the first false one. Without one, both return the last value.
    private sealed class Choice(Kind kind, Node first) : Node
    {
        private readonly List<Node> _options = [first];

        internal static Node Of(Kind kind, Node left, Node right)
        {
            var choice = left is Choice same && same.Operator == kind ? same : new Choice(kind, left);
            choice._options.Add(right);
            return choice;
        }

        private Kind Operator => kind;

        internal override object? Evaluate(object? current, Budget budget)
        {
            object? value = null;
            foreach (var option in _options)
            {
                value = option.Evaluate(current, budget);
                if (IsTrue(value) == (kind == Kind.Or)) break;
            }
            return value;
        }
    }

    private sealed class Not(Node operand) : Node
    {
        internal override object? Evaluate(object? current, Budget budget) => new JValue(!IsTrue(operand.Evaluate(current, budget)));
    }

    // a == b == c compares the result of a == b with c.
    private sealed class Comparison(Node first) : Node
    {
        private readonly List<(Kind Operator, Node Right)> _steps = [];

        internal static Node Of(Kind kind, Node left, Node right)
        {
            var comparison = left as Comparison ?? new Comparison(left);
            comparison._steps.Add((kind, right));
            return comparison;
        }

        internal override object? Evaluate(object? current, Budget budget)
        {
            var value = first.Evaluate(current, budget);
            foreach (var (kind, right) in _steps) value = Compare(kind, value, right.Evaluate(current, budget), budget);
            return value;
        }

        // The specification orders numbers only. Text follows its reference implementation, so that dates can be compared.
        private static object? Compare(Kind kind, object? left, object? right, Budget budget) => kind switch
        {
            Kind.Equal => new JValue(AreEqual(left, right, budget)),
            Kind.NotEqual => new JValue(!AreEqual(left, right, budget)),
            _ => Order(left, right) is { } order ? new JValue(kind switch
            {
                Kind.Less => order < 0,
                Kind.LessOrEqual => order <= 0,
                Kind.Greater => order > 0,
                _ => order >= 0
            }) : null
        };
    }

    private sealed class NewList(List<Node> items) : Node
    {
        internal override object? Evaluate(object? current, Budget budget) =>
            current is null ? null : budget.Collect(items.Select(item => item.Evaluate(current, budget)));
    }

    private sealed class NewObject(List<(string Name, Node Value)> members) : Node
    {
        internal override object? Evaluate(object? current, Budget budget)
        {
            if (current is null) return null;
            var map = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (name, value) in members) map[name] = value.Evaluate(current, budget);
            budget.Take(map.Count);
            return map;
        }
    }

    private sealed class Call(string name, Func<Arguments, object?> body, Node[] arguments) : Node
    {
        internal override object? Evaluate(object? current, Budget budget) =>
            body(new(name, Array.ConvertAll(arguments, argument => argument is Reference ? argument : argument.Evaluate(current, budget)), budget));
    }

    // The &name in sort_by(orders, &name). The parser allows it only where a function expects an expression.
    private sealed class Reference(Node expression) : Node
    {
        internal override object? Evaluate(object? current, Budget budget) => expression.Evaluate(current, budget);
    }
}
