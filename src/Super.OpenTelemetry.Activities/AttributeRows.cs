using System.Activities;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>The attributes of an activity, as rows with a fixed name and an expression each.</summary>
internal static class AttributeRows
{
    /// <summary>
    /// Bind each row under a name that cannot collide with a property of the activity. Call it with the two methods of
    /// the metadata, because code and native activities have different types for it.
    /// </summary>
    internal static void Bind(Dictionary<string, InArgument> rows, Action<Argument, RuntimeArgument> bind, Action<string> reject)
    {
        if (rows.Count > SpanDetails.MaxAttributes) reject($"Use no more than {SpanDetails.MaxAttributes} attributes.");
        foreach (var (name, value) in rows)
        {
            if (CustomAttributes.Validate(name) is { } problem) reject(problem);
            else if (value == null) reject($"The attribute '{name}' needs a value expression.");
            else bind(value, new($"Attributes[{name}]", value.ArgumentType, ArgumentDirection.In));
        }
    }

    /// <summary>What both activities for metrics have in common.</summary>
    internal static void BindMetric(CodeActivityMetadata metadata, string? name, string? unit, Dictionary<string, InArgument> rows)
    {
        if (CustomMetrics.ValidateName(name) is { } wrongName) metadata.AddValidationError(wrongName);
        if (CustomMetrics.ValidateUnit(unit?.Trim()) is { } wrongUnit) metadata.AddValidationError(wrongUnit);
        if (rows.Count > MetricStore.MaxAttributes) metadata.AddValidationError($"Use no more than {MetricStore.MaxAttributes} attributes for a metric.");
        Bind(rows, (value, row) => { metadata.Bind(value, row); metadata.AddArgument(row); }, metadata.AddValidationError);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    internal static KeyValuePair<string, object?>[] Read(Dictionary<string, InArgument> rows, ActivityContext context) =>
        rows.Select(row => new KeyValuePair<string, object?>(row.Key, row.Value.Get(context))).ToArray();
}
