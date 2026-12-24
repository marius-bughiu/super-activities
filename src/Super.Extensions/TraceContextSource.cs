using ActivityContext = System.Activities.ActivityContext;

namespace Super.Extensions;

/// <summary>Trace inputs of Super Initialize or SuperCode.Begin.</summary>
internal readonly record struct TraceInputs(string? TraceParent, string? TraceState);

/// <summary>
/// Finds the caller's trace context for one run. Never cache a result. One executor process can
/// serve several jobs, and each has its own environment and arguments.
/// </summary>
internal static class TraceContextSource
{
    // SUPER-008 looks for the first name on queue and job activities.
    internal const string ParentArgument = "in_TraceParent", StateArgument = "in_TraceState";
    internal const string DiagnosticCode = "SUPER-D022";

    internal static (TraceContext? Caller, bool UseJobKey) Read(RunConfiguration settings, ActivityContext? context, TraceInputs inputs,
        bool automatic = false)
    {
        var rejected = new List<string>();
        var caller = Parse(inputs.TraceParent, inputs.TraceState,
            context != null ? "the inputs of Super Initialize" :
            automatic ? "the workflow arguments" : "the parameters of SuperCode.Begin", rejected);
        if (caller == null && context != null)
            caller = Parse(Argument(context, ParentArgument), Argument(context, StateArgument), "the workflow arguments", rejected);
        caller ??= Parse(settings.EnvironmentValue(TraceContext.TraceParentVariable),
            settings.EnvironmentValue(TraceContext.TraceStateVariable), "the environment", rejected);
        // The value can come from another system. Name only its source.
        if (rejected.Count > 0)
            RunHealth.Warn(DiagnosticCode, $"Super ignored a malformed trace context from {string.Join(" and ", rejected)}.");
        return (caller, UseJobKey(settings));
    }

    /// <summary>The active dispatcher for a trace activity. Without one the activity does nothing, and a warning says why.</summary>
    internal static ExtensionDispatchTrackingParticipant? DispatcherFor(ActivityContext context, string activity)
    {
        var settings = SuperExtensions.StateFor(context).Binding;
        if (settings?.Disabled == true) return null;
        // A host can attach its dispatcher before Super Initialize. The caller is not known yet, and using the
        // trace now would keep the run from joining it.
        if (settings?.Failed != true && SuperExtensions.TryDispatcherFor(context) is { Initialized: true } dispatcher) return dispatcher;
        if (!SuperExtensions.IsTurnedOff(context))
            SuperExtensions.LogDiagnostic(context, DiagnosticCode, $"{activity} has no effect without a successful Super Initialize.");
        return null;
    }

    private static TraceContext? Parse(string? parent, string? state, string source, List<string> rejected)
    {
        if (string.IsNullOrWhiteSpace(parent)) return null;
        if (!TraceContext.TryParse(parent, state, out var context, out bool stateRejected) || stateRejected) rejected.Add(source);
        return context;
    }

    // The public data context shows the arguments that an expression in this place can read.
    private static string? Argument(ActivityContext context, string name)
    {
        try
        {
            var data = context.DataContext;
            return data.GetProperties().Find(name, ignoreCase: true)?.GetValue(data) as string;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return null; }
    }

    private static bool UseJobKey(RunConfiguration settings)
    {
        try
        {
            var text = settings.ResolveOptional(SuperExtensionsSettingKeys.TraceIdFromJobKey);
            if (string.IsNullOrWhiteSpace(text)) return true;
            if (bool.TryParse(text, out bool value)) return value;
        }
        catch (ConfigurationFailure) { }
        RunHealth.Warn(DiagnosticCode, "Super could not read \"Trace ID from job key\" and uses the job key.");
        return true;
    }
}
