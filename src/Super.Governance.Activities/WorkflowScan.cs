using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// A property or argument of an activity. Path includes the property that holds a nested entry,
// such as Fields.ItemCount. Target receives the value of an assignment.
internal readonly record struct ActivityMember(IMemberModel Model, string Name, string Path, IMemberModel? Target = null);

// One workflow as the rules see it: active activities, declared names and the values that
// assignments and defaults give them. Names match within the whole workflow, not per scope.
internal sealed class WorkflowScan
{
    private const int MaxDepth = 4;
    private const string InvokeCode = "UiPath.Core.Activities.InvokeCode";
    private const string MultipleAssign = "UiPath.Core.Activities.MultipleAssign", AssignRow = "UiPath.Core.Activities.AssignOperation";
    // Property names, and the labels in UiPath's guide for Assign.
    private static readonly string[] TargetNames = ["To", "Save to", "To variable"], ValueNames = ["Value", "Value to save", "Set value"];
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
    // Defaults of variables and what assignments store in them.
    internal IReadOnlyList<(string Name, Expression Value)> Values { get; }

    internal WorkflowScan(IWorkflowModel workflow)
    {
        Workflow = workflow;
        CSharp = IsCSharp(workflow.Project?.ExpressionLanguage);
        Activities = AnalyzerModels.Active(workflow).Where(activity => !IsRow(activity)).ToArray();
        AllActivities = AnalyzerModels.Walk(workflow, disabled: true).Select(step => step.Activity).Where(activity => !IsRow(activity)).ToArray();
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
        // If the model hides the rows of a Multiple Assign, any variable can have a new value.
        bool hidden = Activities.Any(activity => AnalyzerModels.TypeName(activity) == MultipleAssign && Members(activity).All(member => member.Target is null));
        _constants = new(() => Values.GroupBy(entry => entry.Name, _types.Comparer)
            .Where(entry => !hidden && TypeOf(entry.Key) == "System.String" && !entry.Any(value => value.Value.IsDynamic))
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
        // Assign declares its value as a plain InArgument, which can hold anything.
        if (name is "System.Activities.InArgument" or "System.Activities.OutArgument" or "System.Activities.InOutArgument")
            return "";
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
        bool csharp = language is null ? CSharp : IsCSharp(language);
        // The code reads the arguments of the activity by name. One of them can be called path, like the type.
        var arguments = Members(activity).Select(member => member.Name).ToHashSet(csharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        return new(Unquote(code.Model.DefinedExpression ?? ""), csharp, name => arguments.Contains(name) ? true : null);
    }

    // Studio shows a Literal<string> between quotes and does not escape its content.
    private Expression Read(string? source, bool? literal = false, bool constants = false) =>
        literal == true ? Expression.FromLiteral(Unquote(source ?? "")) : new(source ?? "", CSharp, name =>
            constants && _constants.Value.Contains(name) ? false : _types.TryGetValue(name, out string? type) ? CanHoldText(type) : null);

    internal static string Unquote(string text) =>
        text.Length > 1 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;

    private IEnumerable<(string Name, string? Text, bool? Literal)> Assignments()
    {
        foreach (var member in Activities.Where(IsAssign).SelectMany(Members))
            if (member.Target is { } target && Read(target).Variable is { } name)
                yield return (name, member.Model.DefinedExpression, member.Model.HasLiteralExpression);
    }

    // An assignment stores its value under the name of a variable, a property or a dictionary key.
    internal string NameOf(ActivityMember member) => member.Target is { } target
        ? Read(target.DefinedExpression + "=\"\"").Literals.LastOrDefault().Name ?? member.Name : member.Name;

    private static bool IsAssign(IActivityModel activity) => AnalyzerModels.TypeName(activity) is
        "System.Activities.Statements.Assign" or "System.Activities.Statements.Assign`1" or MultipleAssign;

    // Studio can show a row of Multiple Assign as an activity. People see only the activity around it.
    private static bool IsRow(IActivityModel? activity) => activity is not null && AnalyzerModels.TypeName(activity) == AssignRow;

    // First member with one of these names. Studio shows labels, so callers list both.
    internal static ActivityMember? Member(IActivityModel activity, params string[] names)
    {
        foreach (var member in AnalyzerModels.Members(activity))
            if (HasName(member, names))
                return new(member, member.DisplayName, member.DisplayName);
        return null;
    }

    private static bool HasName(IMemberModel member, string[] names) => names.Any(name => SameName(member.DisplayName, name));

    // All properties and arguments, including entries of dictionaries and nested objects.
    internal static IEnumerable<ActivityMember> Members(IActivityModel activity) =>
        (activity.Children ?? []).Where(IsRow).Prepend(activity)
            .SelectMany(part => Expand(AnalyzerModels.Members(part), "", 1, IsAssign(activity)));

    private static IEnumerable<ActivityMember> Expand(IEnumerable<IMemberModel> members, string parent, int depth, bool assigns)
    {
        var siblings = members.ToArray();
        var target = assigns ? siblings.FirstOrDefault(member => HasName(member, TargetNames)) : null;
        foreach (var member in siblings)
        {
            string name = member.DisplayName ?? "";
            string path = parent.Length == 0 || name.StartsWith(parent + ".", StringComparison.Ordinal) ? name : $"{parent}.{name}";
            yield return new(member, name, path, HasName(member, ValueNames) ? target : null);
            if (member is IPropertyModel property && depth < MaxDepth)
                foreach (var nested in Expand((property.Properties ?? []).Concat<IMemberModel>(property.Arguments ?? [])
                    .Concat(property.InternalArguments ?? []), path, depth + 1, assigns))
                    yield return nested;
        }
    }

    // "Request URL" is RequestUrl in the XAML and in some package versions.
    internal static bool SameName(string? label, string name) =>
        label is not null && label.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant)
            .SequenceEqual(name.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant));
}
