using System.Reflection;

namespace Super.Extensions.Tests;

// Stands in for the analyzer objects that Studio and the CLI pass to a rule. Throw for a member
// that a test does not expect, which also shows what a rule reads.
internal class AnalyzerProxy : DispatchProxy
{
    private Func<string, object?[]?, object?> _invoke = null!;

    public static T For<T>(Func<string, object?[]?, object?> invoke) where T : class
    {
        var model = Create<T, AnalyzerProxy>();
        ((AnalyzerProxy)(object)model)._invoke = invoke;
        return model;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        _invoke(targetMethod!.Name, args);
}
