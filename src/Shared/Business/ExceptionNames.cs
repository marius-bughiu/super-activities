namespace Super.Shared;

// Lists of exceptions are texts with type names, so a workflow needs no reference to the packages that define them.
internal static class ExceptionNames
{
    // The failure, its inner exceptions and every cause in an aggregate, each once.
    internal static IEnumerable<Exception> Causes(Exception failure)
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

    // The type and its base types.
    internal static IEnumerable<string> Of(Exception error)
    {
        for (var type = error.GetType(); type != null; type = type.BaseType)
        {
            if (type.FullName is string name) yield return name;
        }
    }

    internal static HashSet<string> Parse(string? list) =>
        new((list ?? "").Split([',', ';', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            StringComparer.Ordinal);
}
