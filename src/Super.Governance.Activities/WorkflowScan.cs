using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// A property or argument of an activity. Path includes the property that holds a nested entry,
// such as Fields.ItemCount. Target receives the value of an assignment.
internal readonly record struct ActivityMember(IMemberModel Model, string Name, string Path, IMemberModel? Target = null);

// One workflow as the rules see it: active activities, declared names and the values that
// assignments and defaults give them. A name has the type of the declaration around the activity
// that reads it. Its values count for the whole workflow, whichever scope they belong to.
internal sealed class WorkflowScan
{
    // Names that an activity declares for itself and its children, with their types.
    private sealed record Scope(Scope? Outer, Dictionary<string, string> Types);

    private const int MaxDepth = 4;
    private const string InvokeCode = "UiPath.Core.Activities.InvokeCode";
    private const string MultipleAssign = "UiPath.Core.Activities.MultipleAssign", AssignRow = "UiPath.Core.Activities.AssignOperation";
    // Property names, and the labels in UiPath's guide for Assign.
    private static readonly string[] TargetNames = ["To", "Save to", "To variable"], ValueNames = ["Value", "Value to save", "Set value"];
    private readonly StringComparer _comparer;
    // The last one holds every name, for an activity that the model lists outside of the declaration.
    private readonly Scope _arguments, _declared;
    private readonly Dictionary<IActivityModel, Scope> _scopes = new(ReferenceEqualityComparer.Instance);
    // Defaults of variables and what assignments store in them. The second lookup reads a constant
    // String variable as a literal.
    private readonly ILookup<string, Expression> _values;
    private readonly Lazy<ILookup<string, Expression>> _constantValues;
    private readonly Lazy<HashSet<string>> _constants;
    // Defaults, assignments and outputs with the activity that stores them. An output and a missing default have no value here.
    private readonly Lazy<ILookup<string, (IActivityModel Activity, Expression? Value)>> _writes;
    private readonly Lazy<StepOrder> _order;
    private readonly Lazy<WorkflowFile?> _file;
    private readonly Lazy<bool> _showsAnnotations;

    internal bool CSharp { get; }
    internal IWorkflowModel Workflow { get; }
    internal IReadOnlyList<IActivityModel> Activities { get; }
    // Includes the content of Comment Out, which never runs but ships in the package.
    internal IReadOnlyList<IActivityModel> AllActivities { get; }
    // Variables and workflow arguments, each with an activity that can locate it. Only AllVariables
    // includes the ones declared inside Comment Out.
    internal IReadOnlyList<(IVariableModel Model, IActivityModel? Activity)> Variables { get; }
    internal IReadOnlyList<(IVariableModel Model, IActivityModel? Activity)> AllVariables { get; }
    internal IReadOnlyList<(string Name, Expression Value)> Values { get; }
    internal StepOrder Order => _order.Value;

    internal WorkflowScan(IWorkflowModel workflow)
    {
        Workflow = workflow;
        CSharp = IsCSharp(workflow.Project?.ExpressionLanguage);
        _comparer = CSharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        _arguments = Declare(null, workflow.Arguments ?? []);
        (Activities, AllActivities) = Walk();

        var arguments = (workflow.Arguments ?? []).Select(argument => (Model: (IVariableModel)argument, Activity: (IActivityModel?)workflow.Root)).ToArray();
        (IVariableModel, IActivityModel?)[] Declarations(IEnumerable<IActivityModel> activities) => arguments
            .Concat(activities.SelectMany(Declared, (activity, variable) => (Model: variable, Activity: (IActivityModel?)activity)))
            .Where(entry => !string.IsNullOrEmpty(entry.Model.DisplayName)).ToArray();
        (Variables, AllVariables) = (Declarations(Activities), Declarations(AllActivities));
        _declared = Declare(null, Variables.Select(entry => entry.Model).Concat(Activities.SelectMany(activity => activity.DelegateArguments ?? [])));

        var stored = Variables.Where(entry => !string.IsNullOrEmpty(entry.Model.DefaultValue))
            .Select(entry => (entry.Activity, Name: entry.Model.DisplayName, Text: (string?)entry.Model.DefaultValue, Literal: entry.Model.HasLiteralExpression))
            .Concat(Assignments()).ToArray();
        ILookup<string, Expression> Stored(bool constants) =>
            stored.ToLookup(entry => entry.Name, entry => Read(entry.Activity, entry.Text, entry.Literal, constants), _comparer);
        _values = Stored(constants: false);
        _constantValues = new(() => Stored(constants: true));
        _writes = new(() => stored.Select(entry => (entry.Activity, entry.Name, Value: (Expression?)Read(entry.Activity, entry.Text, entry.Literal)))
            .Concat(Variables.Where(entry => string.IsNullOrEmpty(entry.Model.DefaultValue)).Select(entry => (entry.Activity, Name: entry.Model.DisplayName, Value: (Expression?)null)))
            .Concat(Outputs().Select(entry => (Activity: (IActivityModel?)entry.Activity, entry.Name, Value: (Expression?)null)))
            .Where(entry => entry.Activity is not null).ToLookup(entry => entry.Name, entry => (entry.Activity!, entry.Value), _comparer));
        _order = new(() => new(workflow.Root));
        _file = new(() => WorkflowFile.Open(workflow));
        _showsAnnotations = new(() => AllActivities.Any(activity => !string.IsNullOrEmpty(activity.AnnotationText)));
        Values = _values.SelectMany(entry => entry, (entry, value) => (entry.Key, value)).ToArray();
        // If the model hides the rows of a Multiple Assign, any variable can have a new value.
        bool hidden = Activities.Any(activity => AnalyzerModels.TypeName(activity) == MultipleAssign && Members(activity).All(member => member.Target is null));
        _constants = new(() => Values.Where(_ => !hidden).GroupBy(entry => entry.Name, _comparer)
            .Where(entry => !entry.Any(value => value.Value.IsDynamic)).Select(entry => entry.Key)
            .Intersect(Variables.Where(entry => TypeName(entry.Model.Type) == "System.String").Select(entry => entry.Model.DisplayName), _comparer)
            .Except(External(), _comparer).ToHashSet(_comparer));
    }

    // Names that a caller, a loop or the output of an activity can change.
    private IEnumerable<string> External() => (Workflow.Arguments ?? []).Concat(Activities.SelectMany(activity => activity.DelegateArguments ?? []))
        .Select(argument => argument.DisplayName ?? "").Concat(Outputs().Select(output => output.Name));

    private IEnumerable<(IActivityModel Activity, string Name)> Outputs() =>
        from activity in Activities
        where !IsAssign(activity)
        from member in Members(activity)
        where member.Model is IArgumentModel { Direction: ArgumentDirection.Out or ArgumentDirection.InOut }
        select (activity, Read(activity, member.Model).Variable ?? "");

    // Active activities and all of them, each with the names that it can read.
    private (IActivityModel[] Active, IActivityModel[] All) Walk()
    {
        var activities = new List<(IActivityModel Activity, bool Active)>();
        var pending = new Stack<(IActivityModel Activity, Scope Outer, bool Active)>();
        if (Workflow.Root is { } root)
            pending.Push((root, _arguments, true));
        while (pending.TryPop(out var step))
        {
            var (activity, outer, active) = step;
            var names = Declared(activity).Concat(activity.DelegateArguments ?? []).ToArray();
            var scope = names.Length > 0 ? Declare(outer, names) : outer;
            if (!_scopes.TryAdd(activity, scope))
                continue;
            active &= !Placement.IsDisabled(activity.Type);
            if (!IsRow(activity))
                activities.Add((activity, active));
            foreach (var child in activity.Children ?? [])
                if (child is not null)
                    pending.Push((child, scope, active));
        }
        return (activities.Where(entry => entry.Active).Select(entry => entry.Activity).ToArray(), activities.Select(entry => entry.Activity).ToArray());
    }

    // The model does not say which state or Catch block declares a name. With two types it can hold
    // anything, unless neither of them holds text.
    private Scope Declare(Scope? outer, IEnumerable<IVariableModel> names)
    {
        var types = new Dictionary<string, string>(_comparer);
        foreach (var variable in names)
            if (!string.IsNullOrEmpty(variable.DisplayName))
            {
                string type = TypeName(variable.Type), other = types.GetValueOrDefault(variable.DisplayName, type);
                types[variable.DisplayName] = type == other || !CanHoldText(type) && !CanHoldText(other) ? other : "System.Object";
            }
        return new(outer, types);
    }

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
        // InArgument`1[[System.String, ...]] holds a String, and Nullable`1[[System.Int32, ...]] an Int32 or nothing.
        return (name.EndsWith("Argument`1", StringComparison.Ordinal) || name == "System.Nullable`1")
            && type!.IndexOf("[[", StringComparison.Ordinal) is > 0 and var start
            ? TypeName(type[(start + 2)..].TrimEnd(']')) : name;
    }

    // Type of a variable or argument that the activity can read, or null.
    private string? TypeOf(IActivityModel? activity, string name)
    {
        for (var scope = activity is null ? _arguments : _scopes.GetValueOrDefault(activity, _arguments); scope is not null; scope = scope.Outer)
            if (scope.Types.TryGetValue(name, out string? type))
                return type;
        return _declared.Types.GetValueOrDefault(name);
    }

    // Tells two variables with the same name apart. Both activities read the same one if the results are equal.
    internal (object? Scope, string Name) Declaration(IActivityModel activity, string name)
    {
        string key = CSharp ? name : name.ToUpperInvariant();
        for (var scope = _scopes.GetValueOrDefault(activity, _arguments); scope is not null; scope = scope.Outer)
            if (scope.Types.ContainsKey(name))
                return (scope, key);
        return (null, key);
    }

    internal Expression Read(IActivityModel? activity, IMemberModel member) => activity is not null && IsHidden(member)
        ? Read(activity, _file.Value?.Condition(activity)) : Read(activity, member.DefinedExpression, member.HasLiteralExpression);
    // A name that a property holds as text, such as the key of an entry.
    internal Expression ReadName(IActivityModel activity, string name) => Read(activity, name);
    internal Expression ReadDefault(IActivityModel? activity, IVariableModel variable) => Read(activity, variable.DefaultValue, variable.HasLiteralExpression);

    // The expression and, if it only names a variable, what the workflow stores there, also through
    // copies in other variables. With constants, a String variable that only ever holds literals does
    // not count as a reference.
    internal IEnumerable<Expression> Trace(IActivityModel activity, IMemberModel member, bool constants)
    {
        var pending = new Queue<Expression>([Read(activity, member.DefinedExpression, member.HasLiteralExpression, constants)]);
        // Two variables can hold copies of each other, so each name counts once.
        var names = new HashSet<string>(_comparer);
        while (pending.TryDequeue(out var value))
        {
            yield return value;
            if (value.Variable is { } name && names.Add(name))
                foreach (var stored in (constants ? _constantValues.Value : _values)[name])
                    pending.Enqueue(stored);
        }
    }

    // Like Trace, but only with values that this activity can receive: no value of another variable with the same name,
    // none that a later step stores, and none that is always replaced before. An unknown value is the variable itself.
    internal IEnumerable<Expression> TraceBefore(IActivityModel activity, IMemberModel member)
    {
        var pending = new Queue<(IActivityModel Activity, Expression Value)>([(activity, Read(activity, member))]);
        var names = new HashSet<(object? Scope, string Name)>();
        while (pending.TryDequeue(out var step))
        {
            // A second place that reads the same variable can receive other values.
            var writes = step.Value.Variable is { } name && Declaration(step.Activity, name) is var declaration && names.Add(declaration)
                ? Order.Reaching(_writes.Value[name].Where(write => Declaration(write.Activity, name) == declaration), write => write.Activity, step.Activity).ToArray() : [];
            if (writes.Length == 0 || writes.Any(write => write.Value is null))
                yield return step.Value;
            foreach (var (source, value) in writes)
                if (value is not null)
                    pending.Enqueue((source, value));
        }
    }

    // The model shows the condition of a loop only as the name of the activity that holds the expression.
    private static bool IsHidden(IMemberModel member) =>
        SameName(member.DisplayName, "Condition") && TypeName(member.Type) == "System.Activities.Activity`1";

    // False if the file of the workflow does not have it either.
    internal bool CanRead(IActivityModel activity, IMemberModel member) => !IsHidden(member) || _file.Value?.Condition(activity) is not null;

    // A model without any annotation can hide them, so the file decides then.
    internal string Annotation(IActivityModel activity) =>
        (_showsAnnotations.Value ? activity.AnnotationText : _file.Value?.Annotation(activity)) ?? "";

    // A condition, or a value that becomes a Boolean. The condition of a loop is an activity, and Assign hides the type of its value.
    internal bool IsTest(IActivityModel activity, ActivityMember member) => SameName(member.Name, "Condition")
        || member.Model is IArgumentModel { Direction: not ArgumentDirection.Out } input && TypeName(input.Type) == "System.Boolean"
        || member.Target is { } target && Read(activity, target) is { Tokens: [{ Value: var name }] } variable && variable.TypeOf(name) == "System.Boolean";

    // A number or a date cannot carry a second command into SQL or a script.
    private static bool CanHoldText(string type) =>
        !(type.StartsWith("System.", StringComparison.Ordinal) && Vocabulary.Numbers.Contains(type["System.".Length..], csharp: true));

    // Reads code as code, an argument as an expression and any other property as plain text.
    internal Expression ReadMember(IActivityModel activity, IMemberModel member)
    {
        if (AnalyzerModels.TypeName(activity) == InvokeCode && SameName(member.DisplayName, "Code"))
            return ReadCode(activity)!;
        return member is IArgumentModel ? Read(activity, member) : Expression.FromLiteral(Unquote(member.DefinedExpression ?? ""));
    }

    // Statements of Invoke Code in the language of that activity, or null for another activity.
    internal Expression? ReadCode(IActivityModel activity)
    {
        if (AnalyzerModels.TypeName(activity) != InvokeCode || Member(activity, "Code") is not { } code)
            return null;
        string? language = Member(activity, "Language")?.Model.DefinedExpression;
        bool csharp = language is null ? CSharp : IsCSharp(language);
        // The code reads the arguments of the activity by name. One of them can be called path, like the type.
        var arguments = new Dictionary<string, string>(csharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var member in Members(activity))
            arguments.TryAdd(member.Name, TypeName(member.Model.Type));
        return new(Unquote(code.Model.DefinedExpression ?? ""), csharp,
            name => arguments.TryGetValue(name, out string? type) ? CanHoldText(type) : null, arguments.GetValueOrDefault);
    }

    // Studio shows a Literal<string> between quotes and does not escape its content.
    private Expression Read(IActivityModel? activity, string? source, bool? literal = false, bool constants = false) =>
        literal == true ? Expression.FromLiteral(Unquote(source ?? "")) : new(source ?? "", CSharp, name =>
            constants && _constants.Value.Contains(name) ? false : TypeOf(activity, name) is { } type ? CanHoldText(type) : null, name => TypeOf(activity, name));

    internal static string Unquote(string text) =>
        text.Length > 1 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;

    private IEnumerable<(IActivityModel? Activity, string Name, string? Text, bool? Literal)> Assignments()
    {
        foreach (var activity in Activities.Where(IsAssign))
            foreach (var member in Members(activity))
                if (member.Target is { } target && Read(activity, target).Variable is { } name)
                    yield return (activity, name, member.Model.DefinedExpression, member.Model.HasLiteralExpression);
    }

    // The assignment that a value belongs to, as one statement, or null for any other member. A
    // literal is text and no source.
    internal Expression? ReadAssignment(IActivityModel activity, ActivityMember member) =>
        member.Target is { DefinedExpression: { } target } && member.Model.HasLiteralExpression != true
            ? Read(activity, $"{target} = {member.Model.DefinedExpression}") : null;

    // An assignment stores its value under the name of a variable, a property or a dictionary key.
    internal string NameOf(IActivityModel activity, ActivityMember member) => member.Target is { } target
        ? Read(activity, target.DefinedExpression + "=\"\"").Literals.LastOrDefault().Name ?? member.Name : member.Name;

    internal static bool IsAssign(IActivityModel activity) => AnalyzerModels.TypeName(activity) is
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
