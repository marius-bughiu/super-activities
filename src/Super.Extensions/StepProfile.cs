using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Super.Extensions;

internal enum TransactionResult { None, Successful, FailedBusiness, FailedApplication, Unknown }

/// <summary>An execution of the body of a retry scope.</summary>
internal enum RetryAttempt { None, First, Repeated }

/// <summary>
/// What the definition of an activity says about it. Computed once for each definition of a run. The run summary of
/// a published Diagnostics package and the metrics of a published exporter use it, so follow docs/versioning.md for
/// changes to the types in this file.
/// </summary>
/// <param name="Visible">A step of the workflow. Not an expression, and not a hidden part of another activity or of the runtime.</param>
/// <param name="Listed">Whether an instance can be among the slowest activities.</param>
/// <param name="Retries">Whether the activity is a retry scope with a body.</param>
/// <param name="RetriedBy">The retry scope that repeats this activity as its body.</param>
/// <param name="Transaction">The status that a Set Transaction Status activity assigns.</param>
/// <param name="TakesTransaction">Whether the activity takes the next item from a queue.</param>
internal sealed record StepProfile(bool Visible, bool Listed, bool Retries, Activity? RetriedBy, TransactionResult Transaction,
    bool TakesTransaction)
{
    // Exact names, because the packages are optional. tools/siem/packages.json pins the UiPath types.
    private const string SetTransactionStatus = "UiPath.Core.Activities.SetTransactionStatus",
        GetTransactionItem = "UiPath.Core.Activities.GetQueueItem";

    internal static StepProfile Create(Activity activity, Activity? parent, bool isRoot, bool isInternal)
    {
        bool visible = !isInternal && !IsExpression(activity) && !IsRuntimePart(activity);
        var type = activity.GetType().FullName;
        return new(visible, visible && !IsContainer(activity, isRoot),
            RetryBody(activity) != null, parent != null && ReferenceEquals(RetryBody(parent), activity) ? parent : null,
            type == SetTransactionStatus ? ReadTransaction(activity) : TransactionResult.None, type == GetTransactionItem);
    }

    private static Activity? RetryBody(Activity activity) => (activity.GetType().FullName switch
    {
        "UiPath.Core.Activities.RetryScope" => Value(activity, "ActivityBody"),
        "Super.Activities.RetryWithBackoff" => Value(activity, "Body"),
        _ => null
    } as ActivityDelegate)?.Handler;

    private static bool IsExpression(Activity activity) => activity is ITextExpression ||
        activity is ActivityWithResult && activity.GetType().Namespace == typeof(Literal<>).Namespace;

    // A State Machine runs its content in helper activities of the runtime that no workflow names.
    private static bool IsRuntimePart(Activity activity)
    {
        var type = activity.GetType();
        // A public activity for a type of the project is not visible either.
        if (type.IsGenericType) type = type.GetGenericTypeDefinition();
        return !type.IsVisible && (type.Assembly == typeof(Activity).Assembly || type.Assembly == typeof(Sequence).Assembly);
    }

    // The time of a container is the time of the activities in it. Its arguments and conditions are not such
    // activities, and neither are the hidden parts of an activity, whose Ids extend its own. The content of a
    // workflow class is hidden in the same way, but there it is the workflow.
    private static bool IsContainer(Activity activity, bool isRoot)
    {
        if (activity is CodeScope or CodeWorkflow) return true;
        if (activity is CodeStep) return false;
        foreach (var child in WorkflowInspectionServices.GetActivities(activity))
            if ((isRoot || !child.Id.StartsWith(activity.Id + ".", StringComparison.Ordinal)) &&
                !IsExpression(child) && !IsArgument(activity, child)) return true;
        return false;
    }

    // An ordinary step can return a value too. Only its place tells it apart from the expression of an argument.
    private static bool IsArgument(Activity owner, Activity child) => child is ActivityWithResult &&
        owner.GetType().GetProperties().Any(property => typeof(Argument).IsAssignableFrom(property.PropertyType) &&
            property.GetIndexParameters().Length == 0 && ReferenceEquals((property.GetValue(owner) as Argument)?.Expression, child));

    /// <summary>
    /// Reads the definition only and never the value of an argument. From System activities 25.10 on the
    /// status can be an expression, whose result stays unknown.
    /// </summary>
    internal static TransactionResult ReadTransaction(object activity) => Constant(activity, "Status") switch
    {
        "Successful" => TransactionResult.Successful,
        "Failed" => Constant(activity, "ErrorType") switch
        {
            "Business" => TransactionResult.FailedBusiness,
            "Application" => TransactionResult.FailedApplication,
            _ => TransactionResult.Unknown
        },
        _ => TransactionResult.Unknown
    };

    private static string? Constant(object activity, string property)
    {
        var value = Value(activity, property);
        if (value is Enum fixedValue) return fixedValue.ToString();
        if ((value as Argument)?.Expression is not { } expression) return null;
        if (expression is not ITextExpression { ExpressionText: { } text } code)
            return expression.GetType().Name.StartsWith("Literal`", StringComparison.Ordinal)
                ? (Value(expression, "Value") as Enum)?.ToString() : null;

        // Studio can also write the constant as code. The whole text has to be that one name, because a longer
        // expression can end in the same way. Only the name of the type can stand before it, alone or with its
        // whole namespace. Everything else can be a variable with a property of that name.
        if (expression.ResultType is not { IsEnum: true, FullName: { } type }) return null;
        bool basic = code.Language == "VB";
        var comparison = basic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var constant = Regex.Match(text, $@"^\s*(?<global>{(basic ? @"global\." : "global::")})?(?<type>[\w.]+)\.(?<value>\w+)\s*$",
            RegexOptions.CultureInvariant | (basic ? RegexOptions.IgnoreCase : RegexOptions.None));
        string name = constant.Groups["type"].Value;
        return constant.Success && (name.Equals(type.Replace('+', '.'), comparison) ||
                !constant.Groups["global"].Success && name.Equals(expression.ResultType.Name, comparison))
            ? Enum.GetNames(expression.ResultType).FirstOrDefault(item => item.Equals(constant.Groups["value"].Value, comparison)) : null;
    }

    internal static object? Value(object owner, string property) => owner.GetType().GetProperty(property)?.GetValue(owner);
}

/// <summary>The definitions and the retry scopes of one run. The owner calls it from one thread at a time.</summary>
internal sealed class StepTracker
{
    // Coded runs create definitions as they go and drop them again.
    private readonly ConditionalWeakTable<Activity, StepProfile> _steps = new();
    // Instances of retry scopes that have not started their body yet.
    private readonly List<(Activity Scope, string Instance)> _waiting = [];

    internal RetryAttempt Start(ExtensionExecutionContext context, ExtensionDispatchTrackingParticipant owner, out StepProfile step)
    {
        step = Profile(context, owner);
        var attempt = Attempt(step);
        if (step.Retries) _waiting.Add((context.Definition, context.InstanceId));
        return attempt;
    }

    /// <summary>Returns an attempt only if this record is its first one.</summary>
    internal RetryAttempt End(ExtensionExecutionContext context, ExtensionDispatchTrackingParticipant owner, out StepProfile step)
    {
        step = Profile(context, owner);
        // An attempt whose own input failed has no other record.
        if (context.NeverRan) return context.State == ActivityStates.Faulted ? Attempt(step) : RetryAttempt.None;
        // A scope can end without a single attempt, for example because its settings are invalid.
        if (step.Retries) Leave(context.Definition, context.InstanceId);
        return RetryAttempt.None;
    }

    // The records do not name the scope instance of an attempt. The first attempt follows the start of its scope
    // directly, so it belongs to the latest instance that still waits. If none does, the attempt is a retry.
    // This also holds for a scope that began before the workflow was suspended.
    private RetryAttempt Attempt(StepProfile step) => step.RetriedBy is not { } scope ? RetryAttempt.None
        : Leave(scope, null) ? RetryAttempt.First : RetryAttempt.Repeated;

    private bool Leave(Activity scope, string? instance)
    {
        for (int i = _waiting.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(_waiting[i].Scope, scope) || instance != null && _waiting[i].Instance != instance) continue;
            _waiting.RemoveAt(i);
            return true;
        }
        return false;
    }

    private StepProfile Profile(ExtensionExecutionContext context, ExtensionDispatchTrackingParticipant owner)
    {
        if (_steps.TryGetValue(context.Definition, out var step)) return step;
        step = StepProfile.Create(context.Definition, owner.ParentOf(context.DefinitionId), context.IsRoot,
            owner.IsInternal(context.DefinitionId));
        _steps.Add(context.Definition, step);
        return step;
    }
}
