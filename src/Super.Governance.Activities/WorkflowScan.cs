using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// A property or argument of an activity. Path includes the property that holds a nested entry,
// such as Fields.ItemCount.
internal readonly record struct ActivityMember(IMemberModel Model, string Name, string Path);

// One workflow as the rules see it: active activities, declared names and the values that
// Assign activities and defaults give them. Names match within the whole workflow, not per scope.
internal sealed class WorkflowScan
{
    private const int MaxDepth = 4;
    private const string InvokeCode = "UiPath.Core.Activities.InvokeCode";
    private readonly Dictionary<string, string> _types;
    private readonly ILookup<string, (string? Text, bool? Literal)> _stored;
    private readonly Lazy<HashSet<string>> _constants;

    internal bool CSharp { get; }
    internal IWorkflowModel Workflow { get; }
    internal IReadOnlyList<IActivityModel> Activities { get; }
    // Includes the content of Comment Out, which never runs but ships in the package.
    internal IReadOnlyList<IActivityModel> AllActivities { get; }
    // Variables and workflow arguments, each with an activity that can locate it.
    internal IReadOnlyList<(IVariableModel Model, IActivityModel? Activity)> Variables { get; }
    // Defaults of variables and what Assign activities store in them.
    internal IReadOnlyList<(string Name, Expression Value)> Values { get; }

    internal WorkflowScan(IWorkflowModel workflow)
    {
        Workflow = workflow;
        CSharp = IsCSharp(workflow.Project?.ExpressionLanguage);
        Activities = AnalyzerModels.Active(workflow).ToArray();
        AllActivities = AnalyzerModels.Walk(workflow, disabled: true).Select(step => step.Activity).ToArray();
        _types = new(CSharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

        var arguments = (workflow.Arguments ?? []).Select(argument => (Model: (IVariableModel)argument, Activity: (IActivityModel?)workflow.Root));
        Variables = arguments.Concat(AllActivities.SelectMany(Declared, (activity, variable) => (Model: variable, Activity: (IActivityModel?)activity)))
            .Where(entry => !string.IsNullOrEmpty(entry.Model.DisplayName)).ToArray();
        foreach (var variable in Variables.Select(entry => entry.Model).Concat(AllActivities.SelectMany(activity => activity.DelegateArguments ?? [])))
            if (!string.IsNullOrEmpty(variable.DisplayName))
                _types.TryAdd(variable.DisplayName, TypeName(variable.Type));

        _stored = Variables.Where(entry => !string.IsNullOrEmpty(entry.Model.DefaultValue))
            .Select(entry => (Name: entry.Model.DisplayName, Text: (string?)entry.Model.DefaultValue, Literal: entry.Model.HasLiteralExpression))
            .Concat(Assignments()).ToLookup(entry => entry.Name, entry => (entry.Text, entry.Literal), _types.Comparer);
        Values = _stored.SelectMany(entry => entry, (entry, value) => (entry.Key, Read(value.Text, value.Literal))).ToArray();
        _constants = new(() => Values.GroupBy(entry => entry.Name, _types.Comparer)
            .Where(entry => TypeOf(entry.Key) == "System.String" && !entry.Any(value => value.Value.IsDynamic))
            .Select(entry => entry.Key).Except(External(), _types.Comparer).ToHashSet(_types.Comparer));
    }

    // Names that a caller or the output of an activity can change.
    private IEnumerable<string> External() => (Workflow.Arguments ?? []).Select(argument => argument.DisplayName ?? "").Concat(
        from activity in Activities
        where !IsAssign(activity)
        from member in Members(activity)
        where member.Model is IArgumentModel { Direction: ArgumentDirection.Out or ArgumentDirection.InOut }
        select Read(member.Model).Variable ?? "");

    private static IEnumerable<IVariableModel> Declared(IActivityModel activity) => (activity.Variables ?? [])
        .Concat(activity is IStateMachineModel { States: { } states }
            ? states.SelectMany(state => (state.Variables ?? []).Concat((state.Transitions ?? []).SelectMany(step => step.Variables ?? [])))
            : []);

    internal static bool IsCSharp(string? language) =>
        language?.Contains("C#", StringComparison.OrdinalIgnoreCase) == true
        || language?.Contains("CSharp", StringComparison.OrdinalIgnoreCase) == true;

    // Full type name without assembly and generic arguments, or an empty string.
    internal static string TypeName(string? type)
    {
        string name = (Placement.TypeName(type) ?? "").Split('[', 2)[0];
        // InArgument`1[[System.String, ...]] holds a String.
        return name.EndsWith("Argument`1", StringComparison.Ordinal) && type!.IndexOf("[[", StringComparison.Ordinal) is > 0 and var start
            ? TypeName(type[(start + 2)..].TrimEnd(']')) : name;
    }

    // Type of a variable or argument that this workflow declares, or null.
    internal string? TypeOf(string name) => _types.GetValueOrDefault(name);

    internal Expression Read(IMemberModel member) => Read(member.DefinedExpression, member.HasLiteralExpression);
    internal Expression ReadDefault(IVariableModel variable) => Read(variable.DefaultValue, variable.HasLiteralExpression);

    // The expression and, if it only names a variable, what the workflow stores there. With
    // constants, a String variable that only ever holds literals does not count as a reference.
    internal IEnumerable<Expression> Trace(IMemberModel member, bool constants)
    {
        var value = Read(member.DefinedExpression, member.HasLiteralExpression, constants);
        return value.Variable is not { } name ? [value]
            : _stored[name].Select(entry => Read(entry.Text, entry.Literal, constants)).Prepend(value);
    }

    // A number or a date cannot carry a second command into SQL or a script.
    private static bool CanHoldText(string type) => type is not ("System.Int16" or "System.Int32" or "System.Int64" or "System.Byte"
        or "System.Single" or "System.Double" or "System.Decimal" or "System.Boolean" or "System.Guid"
        or "System.DateTime" or "System.DateTimeOffset" or "System.TimeSpan");

    // Reads code as code, an argument as an expression and any other property as plain text.
    internal Expression ReadMember(IActivityModel activity, IMemberModel member)
    {
        if (AnalyzerModels.TypeName(activity) == InvokeCode && SameName(member.DisplayName, "Code"))
            return ReadCode(activity)!;
        return member is IArgumentModel ? Read(member) : Expression.FromLiteral(Unquote(member.DefinedExpression ?? ""));
    }

    // Statements of Invoke Code in the language of that activity, or null for another activity.
    internal Expression? ReadCode(IActivityModel activity)
    {
        if (AnalyzerModels.TypeName(activity) != InvokeCode || Member(activity, "Code") is not { } code)
            return null;
        string? language = Member(activity, "Language")?.Model.DefinedExpression;
        return new(Unquote(code.Model.DefinedExpression ?? ""), language is null ? CSharp : IsCSharp(language));
    }

    // Studio shows a Literal<string> between quotes and does not escape its content.
    private Expression Read(string? source, bool? literal = false, bool constants = false) =>
        literal == true ? Expression.FromLiteral(Unquote(source ?? "")) : new(source ?? "", CSharp, name =>
            constants && _constants.Value.Contains(name) ? false : _types.TryGetValue(name, out string? type) ? CanHoldText(type) : null);

    internal static string Unquote(string text) =>
        text.Length > 1 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;

    private IEnumerable<(string Name, string? Text, bool? Literal)> Assignments()
    {
        foreach (var activity in Activities.Where(IsAssign))
            if (Member(activity, "To") is { } to && Member(activity, "Value") is { Model: { } value } && Read(to.Model).Variable is { } name)
                yield return (name, value.DefinedExpression, value.HasLiteralExpression);
    }

    // Variable, property or dictionary key that an Assign activity writes, or null.
    internal string? AssignmentTarget(IActivityModel activity) => IsAssign(activity) && Member(activity, "To") is { } to
        ? Read(to.Model.DefinedExpression + "=\"\"").Literals.LastOrDefault().Name : null;

    private static bool IsAssign(IActivityModel activity) =>
        AnalyzerModels.TypeName(activity) is "System.Activities.Statements.Assign" or "System.Activities.Statements.Assign`1";

    // First member with one of these names. Studio shows labels, so callers list both.
    internal static ActivityMember? Member(IActivityModel activity, params string[] names)
    {
        foreach (var member in AnalyzerModels.Members(activity))
            if (names.Any(name => SameName(member.DisplayName, name)))
                return new(member, member.DisplayName, member.DisplayName);
        return null;
    }

    // All properties and arguments, including entries of dictionaries and nested objects.
    internal static IEnumerable<ActivityMember> Members(IActivityModel activity) =>
        AnalyzerModels.Members(activity).SelectMany(member => Expand(member, "", 1));

    private static IEnumerable<ActivityMember> Expand(IMemberModel member, string parent, int depth)
    {
        string name = member.DisplayName ?? "";
        string path = parent.Length == 0 || name.StartsWith(parent + ".", StringComparison.Ordinal) ? name : $"{parent}.{name}";
        yield return new(member, name, path);
        if (member is not IPropertyModel property || depth == MaxDepth)
            yield break;
        foreach (var child in (property.Properties ?? []).Concat<IMemberModel>(property.Arguments ?? [])
            .Concat(property.InternalArguments ?? []))
            foreach (var nested in Expand(child, path, depth + 1))
                yield return nested;
    }

    // "Request URL" is RequestUrl in the XAML and in some package versions.
    internal static bool SameName(string? label, string name) =>
        label is not null && label.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant)
            .SequenceEqual(name.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant));
}
