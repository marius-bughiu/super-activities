using System.Activities;
using System.Text.RegularExpressions;

namespace Super.Extensions;

/// <summary>
/// A destination for metrics. It counts in its ordinary activity callbacks, which no volume setting filters. A
/// published exporter can run with a newer Extensions, so follow docs/versioning.md for changes to the types in this file.
/// </summary>
internal interface IMetricSink : IWorkflowEventExtension
{
    /// <summary>False while the sink sends no metrics. Read when the run binds its extensions.</summary>
    bool AcceptsMetrics { get; }

    /// <summary>One value from the workflow. Its texts are filtered. False if the sink ignores it.</summary>
    bool OnMetric(ExtensionDispatchTrackingParticipant owner, Measurement value);

    /// <summary>Called once for each part of a run, after the last activity and before the run summary.</summary>
    void FinishMetrics(ExtensionDispatchTrackingParticipant owner, RunContext run, RunEnd end);

    /// <summary>The run has no more metrics. Wait for delivery within the sink's own budget.</summary>
    void FlushMetrics();
}

internal enum MetricKind { Histogram, Gauge, Counter }

/// <summary>One value of one metric.</summary>
/// <param name="Name">A valid name.</param>
/// <param name="Kind">How the values are combined.</param>
/// <param name="Value">A finite number.</param>
/// <param name="Unit">UCUM code such as <c>s</c>, or null.</param>
/// <param name="Attributes">Text, Boolean, integer and floating-point values.</param>
/// <param name="Changed">Texts that a rule or the length limit changed. See <see cref="SpanRequest.Changed"/>.</param>
internal sealed record Measurement(string Name, MetricKind Kind, double Value, string? Unit,
    IReadOnlyList<KeyValuePair<string, object>> Attributes, IReadOnlyCollection<string> Changed);

/// <summary>Metrics that a workflow records by name.</summary>
internal static class CustomMetrics
{
    internal const string DiagnosticCode = "SUPER-D047";
    private static readonly string[] ReservedPrefixes = [TelemetrySchema.Prefix, "uipath.", "otel."];

    /// <summary>Explain why a metric cannot have this name. Null if it can.</summary>
    internal static string? ValidateName(string? name)
    {
        // https://opentelemetry.io/docs/specs/otel/metrics/api/#instrument-name-syntax
        if (name == null || !Regex.IsMatch(name, @"\A[A-Za-z][A-Za-z0-9_./-]{0,254}\z", RegexOptions.CultureInvariant))
            return "The name of a metric must start with a letter. Up to 254 letters, digits, dots, hyphens, slashes and underscores can follow.";
        foreach (var prefix in ReservedPrefixes)
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return $"The name of a metric cannot start with '{prefix}'. It is reserved.";
        return null;
    }

    /// <summary>The unit without surrounding spaces, or null if there is none.</summary>
    internal static string? NormalizeUnit(string? unit) => string.IsNullOrWhiteSpace(unit) ? null : unit.Trim();

    /// <summary>Explain why a metric cannot have this unit. Null if it can.</summary>
    internal static string? ValidateUnit(string? unit) => unit == null || unit.Length <= 63 && unit.All(static c => c is > ' ' and <= '~')
        ? null : "The unit of a metric can have up to 63 ASCII characters without spaces, such as s, By or {invoice}.";

    internal static string? Validate(MetricKind kind, string? name, double value, string? unit) =>
        ValidateName(name) ?? ValidateUnit(unit) ??
        (!double.IsFinite(value) ? "The value of a metric must be a finite number."
            : kind == MetricKind.Counter && value < 0 ? "A counter cannot decrease." : null);

    /// <summary>Record a value from a running activity. A problem gives one warning per run and never reaches the workflow.</summary>
    internal static void Record(ActivityContext context, Activity step, MetricKind kind, string? name, double value, string? unit,
        IReadOnlyList<KeyValuePair<string, object?>> attributes)
    {
        var state = SuperExtensions.StateFor(context);
        if (state.Binding?.Disabled == true) return;
        var dispatcher = state.Binding?.Failed == true ? null : SuperExtensions.TryDispatcherFor(context);
        unit = NormalizeUnit(unit);
        var problem = dispatcher?.TakesMetrics == true ? Validate(kind, name, value, unit) : NoDestination;
        if (problem == null) dispatcher!.RecordMetric(step.Id, kind, name!, value, unit, attributes);
        else if (!SuperExtensions.IsTurnedOff(context) && state.Health.FirstMetricWarning(problem == NoDestination))
            SuperExtensions.LogDiagnostic(context, DiagnosticCode, Explain(problem));
    }

    internal const string NoDestination = "No active destination takes metrics. Run Super Initialize first and check the settings of the OpenTelemetry exporter.";

    internal static string Explain(string problem) => "Super ignored a metric of the workflow. " + problem;
}
