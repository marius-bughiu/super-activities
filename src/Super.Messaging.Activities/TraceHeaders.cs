using System.Diagnostics;

namespace Super.Messaging.Activities;

/// <summary>Adds the W3C trace context of the current .NET activity to outgoing headers.</summary>
internal static class TraceHeaders
{
    private const string Parent = "traceparent";

    internal static Dictionary<string, string> AddCurrent(Dictionary<string, string> headers)
    {
        if (Activity.Current is not { IdFormat: ActivityIdFormat.W3C, Id: { } id } current) return headers;
        // A caller that forwards a trace keeps both of its headers.
        if (headers.Keys.Contains(Parent, StringComparer.OrdinalIgnoreCase)) return headers;
        headers[Parent] = id;
        if (!string.IsNullOrEmpty(current.TraceStateString)) headers["tracestate"] = current.TraceStateString;
        return headers;
    }
}
