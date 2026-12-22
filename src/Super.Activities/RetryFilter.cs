namespace Super.Activities;

internal static class RetryFilter
{
    internal static bool Allows(Exception failure, string? retryOn, string? neverRetryOn, bool stopOnBusiness)
    {
        var allowed = Names(retryOn);
        var denied = Names(neverRetryOn);
        var match = allowed.Count == 0;
        var errors = new Stack<Exception>();
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        errors.Push(failure);
        while (errors.TryPop(out var error))
        {
            if (!seen.Add(error)) continue;
            if (error is OperationCanceledException ||
                error.GetType().FullName == "Super.Coordination.Activities.CircuitOpenException") return false;
            for (var type = error.GetType(); type != null; type = type.BaseType)
            {
                if (type.FullName is not string name) continue;
                if (denied.Contains(name) || stopOnBusiness && name == "UiPath.Core.BusinessRuleException") return false;
                match |= allowed.Contains(name);
            }
            if (error is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions) errors.Push(inner);
            }
            else if (error.InnerException != null) errors.Push(error.InnerException);
        }
        return match;
    }

    private static HashSet<string> Names(string? value) =>
        new((value ?? "").Split([',', ';', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            StringComparer.Ordinal);
}
