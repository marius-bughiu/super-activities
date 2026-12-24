namespace Super.OpenTelemetry.Activities;

/// <summary>Which span an activity changes.</summary>
public enum SpanTarget
{
    /// <summary>The innermost Start Span around the step, or the span of the job without one.</summary>
    Current = 0,
    /// <summary>The span of the job.</summary>
    Root = 1,
}
