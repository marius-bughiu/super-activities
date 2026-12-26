using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// Follows a value backwards from the place that uses it to the activity that returned it, through the
// variables of one workflow. StepOrder tells which steps are earlier, so the two branches of an If and
// the steps of a flowchart, a state machine or a Parallel never lead to a result.
internal sealed class ValueFlow
{
    // The step gives a variable its value. A source has no inputs. Any other value comes from the inputs, and from an unknown place if there are none.
    private sealed record Definition(IActivityModel Step, Expression[]? Inputs);

    // A long chain of copies must not exhaust the stack of Studio.
    private const int MaxSteps = 200;
    // These return the content of their input in another form.
    private static readonly string[] Parsers =
    [
        "UiPath.Web.Activities.DeserializeJson`1", "UiPath.Web.Activities.DeserializeJsonArray", "UiPath.Web.Activities.DeserializeXml",
        "Super.Activities.RenderTemplate", "Super.Activities.RenderTemplateFile",
    ];
    private static readonly string[] Loops =
    [
        "System.Activities.Statements.ForEach`1", "System.Activities.Statements.ParallelForEach`1",
        "UiPath.Core.Activities.ForEach`1", "UiPath.Core.Activities.ForEachRow",
    ];
    // The result can never carry the text into a command, or it carries it as one encoded part.
    private static readonly string[] Encoders = ["EscapeDataString", "UrlEncode", "ToBase64String"];
    // An empty text is no danger, so asking for it is no check of the content.
    private static readonly string[] BlankTests = ["IsNullOrEmpty", "IsNullOrWhiteSpace", "IsNothing", "IsDBNull", "Len"];

    // A position says nothing about the content, unless the expression compares it.
    private static readonly string[] Positions = ["IndexOf", "IndexOfAny", "LastIndexOf", "LastIndexOfAny", "InStr", "InStrRev"];

    private readonly WorkflowScan _scan;
    private readonly bool _inline;
    private readonly Dictionary<(object? Scope, string Name), List<Definition>> _definitions = [];
    private readonly Dictionary<Definition, IActivityModel?> _origins = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<(object? Scope, string Name)> _checked = [];

    // checks returns the values that an activity checks. A variable in one of them counts as checked everywhere, whatever the check does.
    // With inline, an expression can also check the value that it passes on, as in If(allowed.Contains(answer), answer, "none").
    internal ValueFlow(WorkflowScan scan, Func<IActivityModel, bool> isSource, Func<IActivityModel, IEnumerable<Expression>> checks, bool inline = false)
    {
        (_scan, _inline) = (scan, inline);
        foreach (var activity in scan.Activities)
            Define(activity, isSource(activity));

        var reads = new Queue<(object? Scope, string Name)>(scan.Activities.SelectMany(activity =>
            checks(activity).SelectMany(value => Names(value, IsQuestion)).Select(name => scan.Declaration(activity, name))));
        // A check of a copy is a check of the original.
        while (reads.TryDequeue(out var name))
            if (_checked.Add(name))
                foreach (var (step, inputs) in _definitions.GetValueOrDefault(name) ?? [])
                    foreach (string source in (inputs ?? []).SelectMany(value => Carried(value)))
                        reads.Enqueue(scan.Declaration(step, source));
    }

    // The source that the value comes from and the variable that brings it, or null.
    internal (IActivityModel Source, string Variable)? Find(IActivityModel use, Expression value)
    {
        foreach (string name in Carried(value))
            if (Origin(use, name, 0) is { } source)
                return (source, name);
        return null;
    }

    private IActivityModel? Origin(IActivityModel use, string name, int steps)
    {
        var declaration = _scan.Declaration(use, name);
        if (steps > MaxSteps || _checked.Contains(declaration) || !_definitions.TryGetValue(declaration, out var definitions))
            return null;
        foreach (var definition in _scan.Order.Reaching(definitions.Where(definition => _scan.Order.Precedes(definition.Step, use)), definition => definition.Step, use))
        {
            if (!_origins.TryGetValue(definition, out var origin))
                _origins[definition] = origin = definition.Inputs is null ? definition.Step
                    : definition.Inputs.SelectMany(input => Carried(input)).Select(input => Origin(definition.Step, input, steps + 1)).FirstOrDefault(source => source is not null);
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

    // Names of the variables whose text the value passes on without a check of its own.
    private IEnumerable<string> Carried(Expression value) => Names(value, (_, index) => Carries(value, index))
        .Where(name => !_inline || !Names(value, (_, index) => Asks(value, index) && IsQuestion(value, index)).Contains(name, value.CSharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase));

    // Only a decision, a length or a comparison depends on the variable here.
    internal static bool Asks(Expression value, int index, Func<int, bool>? assigns = null)
    {
        if (CredentialText.OnlyChecks(value, index, index + 1, assigns))
            return true;
        var (start, end) = CredentialText.Unwrap(value, index, index + 1);
        return value.CSharp ? value.IsWord(end, "switch") || value.At(start - 1).Is("(") && value.IsWord(start - 2, "switch")
            : value.IsWord(start - 1, "Case") && value.IsWord(start - 2, "Select");
    }

    // The text of the variable can become part of the result. A comparison, a length, a number and the key of a lookup cannot bring it there.
    internal static bool Carries(Expression value, int index, Func<int, bool>? assigns = null)
    {
        if (!value.IsDynamic || Asks(value, index, assigns))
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
        var (start, end) = CredentialText.Unwrap(value, index, index + 1);
        int open = value.Enclosing(start);
        if (value.IsWord(open - 1, BlankTests) || value.At(end).Is(".") && value.IsWord(end + 1, "Equals") && value.At(end + 2).Is("(") && IsBlank(end + 3))
            return false;
        // is not null has one word more.
        if (CredentialText.IsComparison(value, end) && IsBlank(value.IsWord(end + 1, "not") ? end + 2 : end + 1)
            || CredentialText.IsComparison(value, start - 1) && IsBlank(start - 2))
            return false;
        bool method = value.At(end).Is(".") && value.IsWord(end + 1, Positions);
        if (!method && !value.IsWord(open - 1, Positions))
            return true;
        int close = method ? value.At(end + 2).Is("(") ? value.After(end + 2) : end + 2 : value.After(open);
        return IsSign(close) || IsSign((method ? start : value.Start(close)) - 1) && !value.At((method ? start : value.Start(close)) - 1).Is("=");

        bool IsBlank(int other) => value.IsNothing(other) || value.At(other) is { Kind: TokenKind.Text, Value: "" } 
            || value.IsWord(other, "Empty", "vbNullString") || value.IsWord(other, "String", "string") && value.IsWord(other + 2, "Empty");
        bool IsSign(int sign) => value.At(sign) is { Kind: TokenKind.Symbol, Value: "=" or "==" or "<>" or "!=" or "<" or ">" or "<=" or ">=" };
    }
}
