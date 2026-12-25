using System.Diagnostics;
using OpenTelemetry.Resources;
using Super.Extensions;
using UiPath.Robot.Activities.Api;
using ActivityContext = System.Activities.ActivityContext;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.AppInsights.Activities;

/// <summary>The process that sent an item, as the portal shows it. Text is already filtered.</summary>
internal sealed record CloudRole
{
    private const string UnknownService = "unknown_service";
    private static readonly string UnknownName = UnknownService + ":" + Path.GetFileNameWithoutExtension(Environment.ProcessPath);

    // The exporter supplies the machine name itself if the instance is missing, even one that redaction withheld.
    private CloudRole(string? name, string? instance, string? version)
    {
        Name = string.IsNullOrWhiteSpace(name) ? UnknownName : name;
        Instance = string.IsNullOrWhiteSpace(instance) ? "unknown" : instance;
        Version = string.IsNullOrWhiteSpace(version) ? null : version;
    }

    internal string Name { get; }
    internal string Instance { get; }
    internal string? Version { get; }

    /// <summary>For an item without any policy that could allow more.</summary>
    internal static CloudRole Unknown { get; } = new(UnknownService, null, null);

    /// <summary>
    /// For an event that names no run. The role in use usually belongs to the same job, but
    /// <paramref name="redaction"/> can withhold what the policy of that job allowed.
    /// </summary>
    internal static CloudRole Of(CloudRole? current, ValueRedaction redaction)
    {
        if (current != null && new CloudRole(redaction.Redact(current.Name), redaction.Redact(current.Instance),
            current.Version == null ? null : redaction.Redact(current.Version)) == current) return current;
        return new(redaction.Redact(UnknownName) ?? UnknownService, redaction.Redact(Environment.MachineName), null);
    }

    internal static CloudRole Of(RunContext run) => new(run.ProcessName, run.MachineName, run.ProcessVersion);

    /// <summary>For a Track Event in a workflow without Super Initialize.</summary>
    internal static CloudRole Of(ActivityContext context, ValueRedaction redaction)
    {
        var job = JobInformation.Read(context.GetExtension<IExecutorRuntime>())
            .Filter(value => value == null ? null : redaction.Redact(value));
        return new(job.ProcessName, redaction.Redact(Environment.MachineName), job.ProcessVersion);
    }

    // Each batch of spans repeats all resource attributes in a metric, so keep them to what the portal needs.
    internal ResourceBuilder Resource()
    {
        var attributes = new Dictionary<string, object>
        {
            [Names.ServiceName] = FieldLimits.Cut(Name, FieldLimits.Role),
            [Names.ServiceInstanceId] = FieldLimits.Cut(Instance, FieldLimits.Role),
        };
        if (Version != null) attributes[Names.ServiceVersion] = FieldLimits.Cut(Version, FieldLimits.Name);
        return ResourceBuilder.CreateEmpty().AddAttributes(attributes);
    }
}

/// <summary>The process and the place in a trace of an item that is not a span.</summary>
internal sealed record TelemetryOrigin(CloudRole Role, TraceContext? Trace = null, string? Operation = null)
{
    /// <summary>The run of an activity or, without one, of the current callback. Null outside of both.</summary>
    internal static TelemetryOrigin? Current(ActivityContext? context = null)
    {
        var dispatcher = context == null ? RuntimeScope.Dispatcher : SuperExtensions.TryDispatcherFor(context);
        return dispatcher?.Correlation is var (run, trace) ? new(CloudRole.Of(run), trace, run.ProcessName) : null;
    }
}
