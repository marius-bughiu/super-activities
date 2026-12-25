using System.Globalization;
using Super.Extensions;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.AppInsights.Activities;

/// <summary>Project the shared vocabulary onto one version of the customEvents wire format.</summary>
internal readonly struct AppInsightsDimensions(bool versioned)
{
    internal bool Versioned => versioned;
    internal const string LegacyPropertyPrefix = "super.property.";

    internal string Key(string attribute) => versioned ? attribute : attribute switch
    {
        Names.ActivityDisplayName => "ActivityName",
        Names.ActivityId => "ActivityId",
        Names.ActivityClrType => "ActivityType",
        Names.ActivityInstanceId => "ActivityInstanceId",
        Names.ActivityState => "State",
        Names.WorkflowInstanceId => "WorkflowInstanceId",
        Names.TraceId => "OperationId",
        Names.ActivityDurationMs => "DurationMs",
        Names.Milestone => "Milestone",
        Names.ArgumentPrefix => "Arg.",
        _ => throw new ArgumentOutOfRangeException(nameof(attribute))
    };

    internal void AddIdentity(Dictionary<string, string> properties, Guid workflow, RunContext? run, bool automatic)
    {
        properties[Key(Names.WorkflowInstanceId)] = workflow.ToString("D");
        // An audit needs the policy on every event. Only an operator who set one gets these new dimensions.
        PolicyFields.AddTo(properties, run?.Policy);
        if (versioned)
        {
            properties[Names.SchemaVersion] = TelemetrySchema.Version;
            if (run?.JobId is { } job) properties[Names.JobKey] = job.ToString("D");
            if (run?.Segment > 1) properties[Names.RunSegment] = run.Segment.ToString(CultureInfo.InvariantCulture);
        }
        else if (automatic) return;

        // Even a standalone Track Event cannot supply its own operation ID.
        if (run != null) properties[Key(Names.TraceId)] = run.TraceId;
        else properties.Remove(Key(Names.TraceId));
    }

    // Legacy and versioned events can share a resource. Never let a user-supplied key
    // impersonate another system's metadata or opt a legacy row into a versioned query.
    internal string Property(string key) =>
        versioned || key.StartsWith(TelemetrySchema.Prefix, StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("uipath.", StringComparison.OrdinalIgnoreCase)
            ? Names.PropertyPrefix + key
            : key;
}
