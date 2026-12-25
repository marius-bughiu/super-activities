using System.Activities;
using System.Activities.Statements;
using System.Activities.Validation;
using System.Reflection;

namespace Super.Shared;

/// <summary>
/// Finds activities that suspend the job. A scope blocks persistence, so UiPath's Wait activities would
/// neither suspend nor fail in its body. The job would keep what the scope holds and hang.
/// </summary>
/// <param name="holding">What the scope does meanwhile, such as "it holds a lock". Part of the message.</param>
internal sealed class SuspendGuard<TScope>(string holding) where TScope : Activity
{
    // Read from the metadata of UiPath's packages. docs/coordination-stores.md names the versions.
    private const string Persistent = "UiPath.Activities.Contracts.Persistence.PersistentActivityAttribute";
    private const string DependsOn = "UiPath.Platform.Attributes.ValidatePersistenceDependsOnAttribute";

    /// <summary>Reports the problem while the workflow is designed, and again before it starts.</summary>
    internal Constraint CreateConstraint()
    {
        var scope = new DelegateInArgument<TScope>();
        var validation = new DelegateInArgument<ValidationContext>();
        return new Constraint<TScope>
        {
            Body = new ActivityAction<TScope, ValidationContext>
            {
                Argument1 = scope,
                Argument2 = validation,
                Handler = new Check
                {
                    Scope = scope,
                    Holding = holding,
                    Content = new InArgument<IEnumerable<Activity>>(new GetChildSubtree { ValidationContext = validation })
                }
            }
        };
    }

    /// <summary>Checks a running scope, for hosts that do not evaluate constraints.</summary>
    internal string? Inspect(TScope scope) => Problem(scope, Content(scope), holding);

    private static IEnumerable<Activity> Content(Activity parent) =>
        WorkflowInspectionServices.GetActivities(parent).SelectMany(child => Content(child).Prepend(child));

    private static string? Problem(TScope scope, IEnumerable<Activity> content, string holding) =>
        content.FirstOrDefault(Suspends) is { } activity
            ? $"'{scope.DisplayName}' cannot contain '{activity.DisplayName}', because a job cannot be suspended while " +
              $"{holding}. Move this activity before or after the scope."
            : null;

    private static bool Suspends(Activity activity)
    {
        if (activity is Persist) return true;
        try
        {
            var attributes = Attributes(activity.GetType()).ToList();
            if (attributes.All(attribute => attribute.AttributeType.FullName != Persistent)) return false;
            // Run Job suspends only in one of its execution modes. It names the property and that value.
            return attributes.FirstOrDefault(attribute => attribute.AttributeType.FullName == DependsOn)
                ?.ConstructorArguments is not [{ Value: string property }, var value, ..]
                || activity.GetType().GetProperty(property)?.GetValue(activity)?.ToString() == value.Value?.ToString();
        }
        // The Robot cannot suspend for an activity whose attributes are not deployed.
        catch (Exception) { return false; }
    }

    // Reads the metadata only. Creating the attributes would fail when a designer assembly is not deployed.
    private static IEnumerable<CustomAttributeData> Attributes(Type? type)
    {
        for (; type is not null; type = type.BaseType)
            foreach (var attribute in type.GetCustomAttributesData())
                yield return attribute;
    }

    private sealed class Check : NativeActivity
    {
        internal string Holding { get; init; } = "";
        public InArgument<TScope> Scope { get; set; } = new();
        public InArgument<IEnumerable<Activity>> Content { get; set; } = new();

        protected override void Execute(NativeActivityContext context)
        {
            if (Problem(Scope.Get(context), Content.Get(context), Holding) is { } problem)
                Constraint.AddValidationError(context, new ValidationError(problem, false, "Body"));
        }
    }
}
