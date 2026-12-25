namespace Super.Extensions;

/// <summary>How a destination aggregates the values that a workflow records under one metric name.</summary>
public enum MetricInstrument
{
    /// <summary>Count the values, add them up and sort them into buckets for percentiles, such as durations or amounts.</summary>
    Histogram,
    /// <summary>Keep only the latest value, such as the length of a list.</summary>
    Gauge,
}
