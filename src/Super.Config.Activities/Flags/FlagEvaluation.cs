using System.Globalization;
using System.Text.Json;
using Super.Extensions;
using UiPath.Robot.Activities.Api;
using ActivityContext = System.Activities.ActivityContext;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Config.Activities.Flags;

/// <param name="Value">The value of the variant, or null if the default value of the activity counts.</param>
internal sealed record FlagResult(object? Value, string? Variant, string Reason, string Source);

/// <summary>What an activity asks for.</summary>
internal sealed record FlagRequest(string? Key, FlagValueType Type, string? Flags, bool Refresh, string? TargetingKey,
    Dictionary<string, object>? Attributes);

internal static class FlagEvaluation
{
    // The reasons of OpenFeature.
    internal const string Static = "STATIC", Default = "DEFAULT", Match = "TARGETING_MATCH", Disabled = "DISABLED", Error = "ERROR";
    internal const string DefaultSource = "Default";

    /// <summary>A problem with the flags gives the default value and a warning. Only a wrong input of the activity throws.</summary>
    internal static FlagResult Run(ActivityContext context, FlagRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Key) || request.Key.Length > FlagSet.MaxKeyLength || request.Key.Any(char.IsControl))
            throw new InvalidOperationException("Provide the key of a feature flag with up to 160 characters.");
        var settings = (RunConfiguration)SuperExtensions.SettingsForRun(context);
        var runtime = context.GetExtension<IExecutorRuntime>();
        var job = JobInformation.Read(runtime);
        var run = RunFlags.For(settings, job.ProjectDirectory ?? Environment.CurrentDirectory);
        using var scope = new RuntimeScope(runtime, settings);
        var source = run.Source(settings, request.Flags, request.Refresh);

        FlagResult result;
        string? problem = null;
        try
        {
            result = source.Flags is null ? new(null, null, Error, DefaultSource)
                : Evaluate(source.Flags, request.Key, request.Type, Context(context, settings, job, request), source.Origin);
        }
        catch (FlagException ex)
        {
            (result, problem) = (new(null, null, Error, DefaultSource), ex.Message);
        }
        // JSON can hold text that .NET cannot read, such as half of an emoji. This shows only when the flag is used.
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            (result, problem) = (new(null, null, Error, DefaultSource), "Its definition could not be read.");
        }

        // One broken source would repeat the same warning for every flag.
        if (source.Problem is { } missing && run.IsNew("", null, missing, ""))
            DiagnosticLog.Write(runtime, "SUPER-D060", $"Super found no feature flags. {missing} The activities use their default values.",
                TraceEventType.Warning);
        if (!run.IsNew(request.Key, result.Variant, problem ?? result.Reason, result.Source)) return result;
        if (problem != null)
            DiagnosticLog.Write(runtime, "SUPER-D061", $"The feature flag {request.Key} could not be used. {problem} The activity uses its default value.",
                TraceEventType.Warning);
        else
            DiagnosticLog.Write(runtime, "SUPER-D062", $"The feature flag {request.Key} has the variant {result.Variant ?? "none"}. " +
                $"reason={result.Reason} source={result.Source}", TraceEventType.Information);
        return result;
    }

    internal static FlagResult Evaluate(FlagSet flags, string key, FlagValueType type,
        IReadOnlyDictionary<string, object?> attributes, string source)
    {
        var flag = flags.Find(key) ?? throw new FlagException("There is no flag with this key.");
        if (!flag.Enabled) return new(null, null, Disabled, DefaultSource);
        string reason = flag.Targeting is null ? Static : Default;
        string? variant = flag.DefaultVariant;
        if (flag.Targeting is { } targeting)
        {
            object? selected = new FlagRules(flags, key, attributes).Evaluate(targeting);
            if (selected is not (null or string or bool)) throw new FlagException("The rules do not give the name of a variant.");
            if (selected != null) (variant, reason) = (FlagRules.Text(selected), Match);
        }
        if (variant is null) return new(null, null, Default, DefaultSource);
        if (!flag.Variants.TryGetValue(variant, out var value)) throw new FlagException("The rules give the name of a variant that does not exist.");
        return new(Convert(value, type), variant, reason, source);
    }

    private static object Convert(JsonElement value, FlagValueType type) => (type, value.ValueKind) switch
    {
        (FlagValueType.Boolean, JsonValueKind.True) => true,
        (FlagValueType.Boolean, JsonValueKind.False) => false,
        (FlagValueType.String, JsonValueKind.String) => value.GetString()!,
        (FlagValueType.Number, JsonValueKind.Number) when value.TryGetDecimal(out decimal number) => number,
        (FlagValueType.Json, _) => value.GetRawText(),
        _ => throw new FlagException($"Its value is not of the type {type}.")
    };

    /// <summary>Reads the default value of an activity. A wrong one is an error in the workflow, so it always fails.</summary>
    internal static object ReadDefault(string? text, FlagValueType type)
    {
        if (type == FlagValueType.Boolean && string.IsNullOrWhiteSpace(text)) return false;
        if (text is null) throw new InvalidOperationException("Provide a default value for this type of feature flag.");
        switch (type)
        {
            case FlagValueType.Boolean when bool.TryParse(text, out bool flag): return flag;
            case FlagValueType.String: return text;
            case FlagValueType.Number when decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number): return number;
            case FlagValueType.Json:
                try
                {
                    using var document = JsonDocument.Parse(text);
                    return text;
                }
                catch (JsonException) { break; }
        }
        throw new InvalidOperationException($"The default value of the feature flag is not of the type {type}.");
    }

    // Everything stays in this process. The user name is left out, and no value is logged.
    private static Dictionary<string, object?> Context(ActivityContext context, RunConfiguration settings, JobInformation job,
        FlagRequest request)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["processName"] = job.ProcessName,
            ["processVersion"] = job.ProcessVersion,
            ["projectId"] = job.ProjectId,
            ["jobId"] = job.JobId?.ToString(),
            ["machineName"] = RunContext.TryRead(() => Environment.MachineName),
            ["environment"] = (settings.Layers as ConfigurationCatalog)?.EnvironmentName,
            [FlagRules.TargetingKey] = (job.JobId ?? context.WorkflowInstanceId).ToString()
        };
        // Before Super Initialize nothing knows these labels, and asking for them would fix an empty identity.
        if (context.GetExtension<ExtensionDispatchTrackingParticipant>() is { Initialized: true } dispatcher)
        {
            var run = dispatcher.ContextFor(context.WorkflowInstanceId);
            result["robotName"] = run.RobotName;
            result["folderName"] = run.FolderName;
            result["tenantName"] = run.TenantName;
            result["organizationId"] = run.OrganizationId;
        }
        foreach (var (name, value) in request.Attributes ?? [])
            result[name] = value switch
            {
                null or string or bool => value,
                byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal =>
                    System.Convert.ToDouble(value, CultureInfo.InvariantCulture),
                Guid id => id.ToString(),
                Enum item => item.ToString(),
                _ => throw new FlagException("An attribute is not a text, a number or a Boolean value.")
            };
        if (!string.IsNullOrEmpty(request.TargetingKey)) result[FlagRules.TargetingKey] = request.TargetingKey;
        return result;
    }
}
