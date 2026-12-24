using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Text.RegularExpressions;
using Super.Extensions;

namespace Super.Diagnostics.Activities;

internal enum TransactionResult { None, Successful, FailedBusiness, FailedApplication, Unknown }

/// <summary>What the definition of an activity says about it. Computed once for each definition of a run.</summary>
/// <param name="Listed">Whether an instance can be among the slowest activities.</param>
/// <param name="RetryBody">The part that a retry scope repeats. Null for every other activity.</param>
/// <param name="Transaction">The status that a Set Transaction Status activity assigns.</param>
internal sealed record StepProfile(bool Listed, Activity? RetryBody, TransactionResult Transaction)
{
    // Exact names, because the packages are optional. tools/siem/packages.json pins the UiPath types.
    private const string SetTransactionStatus = "UiPath.Core.Activities.SetTransactionStatus";

    internal static StepProfile Create(Activity activity, bool isRoot, bool isInternal)
    {
        string? type = activity.GetType().FullName;
        var body = type switch
        {
            "UiPath.Core.Activities.RetryScope" => Value(activity, "ActivityBody"),
            "Super.Activities.RetryWithBackoff" => Value(activity, "Body"),
            _ => null
        };
        return new(!isInternal && !IsExpression(activity) && !IsRuntimePart(activity) && !IsContainer(activity, isRoot), (body as ActivityDelegate)?.Handler,
            type == SetTransactionStatus ? ReadTransaction(activity) : TransactionResult.None);
    }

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
        var expression = (value as Argument)?.Expression;
        if (expression is not ITextExpression { ExpressionText: { } text })
            return expression == null || !expression.GetType().Name.StartsWith("Literal`", StringComparison.Ordinal)
                ? null : (Value(expression, "Value") as Enum)?.ToString();
        // Studio can also write the constant as code, with or without the namespace. The whole text has to be
        // that one name, because a longer expression can end in the same way.
        var constant = Regex.Match(text, @"^\s*(global::)?(\w+\.)*(?<type>\w+)\.(?<value>\w+)\s*$", RegexOptions.CultureInvariant);
        return constant.Success && constant.Groups["type"].Value == expression.ResultType.Name ? constant.Groups["value"].Value : null;
    }

    private static object? Value(object owner, string property) => owner.GetType().GetProperty(property)?.GetValue(owner);
}
