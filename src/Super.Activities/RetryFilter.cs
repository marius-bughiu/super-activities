using Super.Shared;

namespace Super.Activities;

internal static class RetryFilter
{
    internal static bool Allows(Exception failure, string? retryOn, string? neverRetryOn, bool stopOnBusiness)
    {
        var allowed = ExceptionNames.Parse(retryOn);
        var denied = ExceptionNames.Parse(neverRetryOn);
        var match = allowed.Count == 0;
        foreach (var error in ExceptionNames.Causes(failure))
        {
            // Another attempt cannot help a cancelled operation, a failing process or an open circuit.
            if (error is OperationCanceledException || IsFatal(error) ||
                error.GetType().FullName == "Super.Coordination.Activities.CircuitOpenException" ||
                stopOnBusiness && IsBusiness(error)) return false;
            foreach (var name in ExceptionNames.Of(error))
            {
                if (denied.Contains(name)) return false;
                match |= allowed.Contains(name);
            }
        }
        return match;
    }

    // An empty allow-list above accepts every eligible failure. Here it accepts none.
    internal static bool Lists(Exception failure, string? types) =>
        ExceptionNames.Parse(types).Count > 0 && Allows(failure, types, null, stopOnBusiness: true);

    // These errors must reach the user even if the workflow is already being canceled.
    internal static bool IsBusinessOrFatal(Exception failure) =>
        ExceptionNames.Causes(failure).Any(error => IsFatal(error) || IsBusiness(error));

    // The validation activities raise their own type in a project without UiPath's.
    private static bool IsBusiness(Exception error) =>
        error is DataValidationException || ExceptionNames.Of(error).Contains(BusinessFailure.TypeName);

    private static bool IsFatal(Exception error) =>
        error is OutOfMemoryException or StackOverflowException or AccessViolationException or ThreadAbortException;
}
