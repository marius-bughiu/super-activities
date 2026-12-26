using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// Follows a value backwards from the place that uses it to the activity that returned it, through the
// variables of one workflow. A step counts as earlier only if one Sequence runs both, so the two branches
// of an If and the steps of a flowchart, a state machine or a Parallel never lead to a result.
internal sealed class ValueFlow
{
    // The step gives a variable its value. A source has no inputs. Any other value comes from the inputs, and from an unknown place if there are none.
    private sealed record Definition(IActivityModel Step, Expression[]? Inputs);

    // A long chain of copies must not exhaust the stack of Studio.
    private const int MaxSteps = 200;
    private const string Sequence = "System.Activities.Statements.Sequence";
    private static readonly string[] Hidden = ["System.Activities.Statements.Flowchart", "System.Activities.Statements.StateMachine"];
    // These return the content of their input in another form.
    private static readonly string[] Parsers =
        ["UiPath.Web.Activities.DeserializeJson`1", "UiPath.Web.Activities.DeserializeJsonArray", "UiPath.Web.Activities.DeserializeXml"];
    private static readonly string[] Loops =
    [
        "System.Activities.Statements.ForEach`1", "System.Activities.Statements.ParallelForEach`1",
        "UiPath.Core.Activities.ForEach`1", "UiPath.Core.Activities.ForEachRow",
    ];
    // The result can never carry the text into a command, or it carries it as one encoded part.
    private static readonly string[] Encoders = ["EscapeDataString", "UrlEncode", "ToBase64String"];
    // An empty text is no danger, so asking for it is no check of the content.
    private static readonly string[] BlankTests = ["IsNullOrEmpty", "IsNullOrWhiteSpace", "IsNothing", "IsDBNull"];

    private readonly WorkflowScan _scan;
    private readonly Dictionary<IActivityModel, (IActivityModel? Parent, int Position, int Depth)> _places = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(object? Scope, string Name), List<Definition>> _definitions = [];
    private readonly Dictionary<Definition, IActivityModel?> _origins = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<(object? Scope, string Name)> _checked = [];

    // checks returns the values that an activity checks. A variable in one of them counts as checked everywhere, whatever the check does.
    internal ValueFlow(WorkflowScan scan, Func<IActivityModel, bool> isSource, Func<IActivityModel, IEnumerable<Expression>> checks)
    {
        _scan = scan;
        var pending = new Stack<IActivityModel>();
        if (scan.Workflow.Root is { } root && _places.TryAdd(root, (null, 0, 0)))
            pending.Push(root);
        while (pending.TryPop(out var parent))
        {
            int position = 0, depth = _places[parent].Depth + 1;
            foreach (var child in parent.Children ?? [])
                if (child is not null && _places.TryAdd(child, (parent, position++, depth)))
                    pending.Push(child);
        }
        foreach (var activity in scan.Activities)
            Define(activity, isSource(activity));

        var reads = new Queue<(object? Scope, string Name)>(scan.Activities.SelectMany(activity =>
            checks(activity).SelectMany(value => Names(value, IsQuestion)).Select(name => scan.Declaration(activity, name))));
        // A check of a copy is a check of the original.
        while (reads.TryDequeue(out var name))
            if (_checked.Add(name))
                foreach (var (step, inputs) in _definitions.GetValueOrDefault(name) ?? [])
                    foreach (string source in (inputs ?? []).SelectMany(value => Names(value, Carries)))
                        reads.Enqueue(scan.Declaration(step, source));
    }

    // The source that the value comes from and the variable that brings it, or null.
    internal (IActivityModel Source, string Variable)? Find(IActivityModel use, Expression value)
    {
        foreach (string name in Names(value, Carries))
            if (Origin(use, name, 0) is { } source)
                return (source, name);
        return null;
    }

    private IActivityModel? Origin(IActivityModel use, string name, int steps)
    {
        var declaration = _scan.Declaration(use, name);
        if (steps > MaxSteps || _checked.Contains(declaration) || !_definitions.TryGetValue(declaration, out var definitions))
            return null;
        var earlier = definitions.Where(definition => Precedes(definition.Step, use)).ToArray();
        foreach (var definition in earlier)
        {
            // Another step stores a new value on the way.
            if (earlier.Any(other => other.Step != definition.Step && IsAlwaysAfter(other.Step, definition.Step)))
                continue;
            if (!_origins.TryGetValue(definition, out var origin))
                _origins[definition] = origin = definition.Inputs is null ? definition.Step
                    : definition.Inputs.SelectMany(input => Names(input, Carries)).Select(input => Origin(definition.Step, input, steps + 1)).FirstOrDefault(source => source is not null);
            if (origin is not null)
                return origin;
        }
        return null;
    }

    private void Define(IActivityModel activity, bool source)
    {
        string type = AnalyzerModels.TypeName(activity);
        foreach (var member in WorkflowScan.Members(activity))
            if (WorkflowScan.IsAssign(activity))
            {
                if (member.Target is { } target)
                    Store(target, [_scan.Read(activity, member.Model)]);
            }
            else if (member.Model is IArgumentModel { Direction: ArgumentDirection.Out or ArgumentDirection.InOut } output && !IsElement(output.Type))
                Store(output, source ? null : Parsers.Contains(type) ? Inputs(activity).ToArray() : []);
        // The item of a loop comes from its list.
        if (source || Loops.Contains(type))
            foreach (var item in activity.DelegateArguments ?? [])
                if (!string.IsNullOrEmpty(item.DisplayName))
                    Add(_scan.Declaration(activity, item.DisplayName), source ? null : Inputs(activity).ToArray());

        void Store(IMemberModel target, Expression[]? inputs)
        {
            if (_scan.Read(activity, target).Variable is { } name)
                Add(_scan.Declaration(activity, name), inputs);
        }

        void Add((object? Scope, string Name) declaration, Expression[]? inputs)
        {
            if (!_definitions.TryGetValue(declaration, out var list))
                _definitions[declaration] = list = [];
            list.Add(new(activity, inputs));
        }
    }

    internal IEnumerable<Expression> Inputs(IActivityModel activity) => WorkflowScan.Members(activity)
        .Where(member => member.Model is IArgumentModel { Direction: ArgumentDirection.In or ArgumentDirection.InOut } input && !IsElement(input.Type))
        .Select(member => _scan.Read(activity, member.Model));

    // A reference to a window or a control holds no text of its own.
    internal static bool IsElement(string? type) => WorkflowScan.TypeName(type).Split('.')[^1] is "UiElement" or "Browser" or "Window";

    // Names of the variables in the value for which the condition holds at least once.
    private static IEnumerable<string> Names(Expression value, Func<Expression, int, bool> condition) => Enumerable.Range(0, value.Tokens.Count)
        .Where(index => value.IsReference(index) && condition(value, index)).Select(index => value.Tokens[index].Value).Distinct();

    // The text of the variable can become part of the result. A comparison, a length, a number and the key of a lookup cannot bring it there.
    internal static bool Carries(Expression value, int index)
    {
        if (!value.IsDynamic || CredentialText.OnlyChecks(value, index, index + 1))
            return false;
        for (int open = value.Enclosing(index); open >= 0; open = value.Enclosing(open))
        {
            var call = value.At(open - 1);
            if (call.Kind != TokenKind.Word || value.IsGroup(open))
                continue;
            if (value.IsWord(open - 1, Encoders) || Vocabulary.Conversions.Contains(call.Value, value.CSharp) || !call.Member && value.IsReference(open - 1)
                || value.IsWord(open - 1, "Parse", "ParseExact") && value.At(open - 3) is { Kind: TokenKind.Word } type && Vocabulary.Numbers.Contains(type.Value, value.CSharp))
                return false;
        }
        return true;
    }

    // The value asks about the variable, and about more than whether it is empty.
    internal static bool IsQuestion(Expression value, int index)
    {
        if (value.Enclosing(index) is >= 0 and var open && value.IsWord(open - 1, BlankTests))
            return false;
        foreach (int other in new[] { index - 2, index + 2 })
            if (CredentialText.IsComparison(value, (index + other) / 2)
                && (value.IsNothing(other) || value.At(other) is { Kind: TokenKind.Text, Value: "" } || value.IsWord(other, "String", "string", "Empty", "vbNullString")))
                return false;
        return true;
    }

    // The first step ends before the second one starts, or it contains it. The model does not show the conditions of a flowchart
    // or a state machine. One of them can check the value, so nothing is followed into them or out of them.
    private bool Precedes(IActivityModel first, IActivityModel second)
    {
        if (first == second || Meet(first, second) is not { } meeting)
            return false;
        return (meeting.Common == first || AnalyzerModels.TypeName(meeting.Common) == Sequence && meeting.First < meeting.Second)
            && !Between(meeting.Common, first).Concat(Between(meeting.Common, second)).Any(step => Hidden.Contains(AnalyzerModels.TypeName(step)));
    }

    private IEnumerable<IActivityModel> Between(IActivityModel outer, IActivityModel step)
    {
        while (step != outer && _places[step].Parent is { } parent && (step = parent) != outer)
            yield return step;
    }

    // Whenever the earlier step ran, the later one runs too. Only sequences stand between it and the one that they share.
    private bool IsAlwaysAfter(IActivityModel later, IActivityModel earlier) => Precedes(earlier, later)
        && Between(Meet(earlier, later)!.Value.Common, later).All(step => AnalyzerModels.TypeName(step) == Sequence);

    // The closest activity that contains both, and the positions of its children that lead to them. A position is -1 for the activity itself.
    private (IActivityModel Common, int First, int Second)? Meet(IActivityModel first, IActivityModel second)
    {
        if (!_places.TryGetValue(first, out var left) || !_places.TryGetValue(second, out var right))
            return null;
        int from = -1, to = -1;
        while (first != second)
            if (left.Depth >= right.Depth)
            {
                if (left.Parent is null)
                    return null;
                (first, from) = (left.Parent, left.Position);
                left = _places[first];
            }
            else
            {
                (second, to) = (right.Parent!, right.Position);
                right = _places[second];
            }
        return (first, from, to);
    }
}
