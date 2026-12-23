namespace Super.Activities;

internal static class RetryFilter
{
    internal static bool Allows(Exception failure, string? retryOn, string? neverRetryOn, bool stopOnBusiness)
    {
        var allowed = Names(retryOn);
        var denied = Names(neverRetryOn);
        var match = allowed.Count == 0;
        foreach (var error in Causes(failure))
        {
            // Another attempt cannot help a cancelled operation, a failing process or an open circuit.
            if (error is OperationCanceledException || IsFatal(error) ||
                error.GetType().FullName == "Super.Coordination.Activities.CircuitOpenException") return false;
            foreach (var name in TypeNames(error))
            {
                if (denied.Contains(name) || stopOnBusiness && name == BusinessRule) return false;
                match |= allowed.Contains(name);
            }
        }
        return match;
    }

    // An empty allow-list above accepts every eligible failure. Here it accepts none.
    internal static bool Lists(Exception failure, string? types) =>
        Names(types).Count > 0 && Allows(failure, types, null, stopOnBusiness: true);

    // These errors must reach the user even if the workflow is already being canceled.
    internal static bool IsBusinessOrFatal(Exception failure) =>
        Causes(failure).Any(error => IsFatal(error) || TypeNames(error).Contains(BusinessRule));

    private const string BusinessRule = "UiPath.Core.BusinessRuleException";

    private static bool IsFatal(Exception error) =>
        error is OutOfMemoryException or StackOverflowException or AccessViolationException or ThreadAbortException;

    // The failure, its inner exceptions and every cause in an aggregate, each once.
    private static IEnumerable<Exception> Causes(Exception failure)
    {
        var errors = new Stack<Exception>();
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        errors.Push(failure);
        while (errors.TryPop(out var error))
        {
            if (!seen.Add(error)) continue;
            yield return error;
            if (error is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions) errors.Push(inner);
            }
            else if (error.InnerException != null) errors.Push(error.InnerException);
        }
    }

    private static IEnumerable<string> TypeNames(Exception error)
    {
        for (var type = error.GetType(); type != null; type = type.BaseType)
        {
            if (type.FullName is string name) yield return name;
        }
    }

    private static HashSet<string> Names(string? value) =>
        new((value ?? "").Split([',', ';', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            StringComparer.Ordinal);
}
