using Super.Shared;

namespace Super.Coordination.Activities;

/// <summary>Decides whether an exception from a body says that its dependency has a problem.</summary>
internal static class FailureFilter
{
    // The first is UiPath's. The second comes from the validation activities of M.Super.Activities.
    private static readonly string[] Business = ["UiPath.Core.BusinessRuleException", "Super.Activities.DataValidationException"];

    internal static bool Counts(Exception failure, string? countOn, string? neverCountOn)
    {
        var causes = ExceptionNames.Causes(failure).ToList();
        var names = causes.SelectMany(ExceptionNames.Of).ToHashSet();
        if (names.Overlaps(ExceptionNames.Parse(neverCountOn))) return false;
        if (ExceptionNames.Parse(countOn) is { Count: > 0 } listed) return names.Overlaps(listed);
        return !names.Overlaps(Business) &&
            // An inner scope of this package refused or lost something before or beside the dependency.
            causes.All(error => error.GetType().Assembly != typeof(FailureFilter).Assembly) &&
            // HttpClient reports its own timeout as a cancellation with a TimeoutException inside.
            (causes.Any(error => error is TimeoutException) || causes.All(error => error is not OperationCanceledException));
    }
}
