using Super.Extensions;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.OpenTelemetry.Activities;

/// <summary>Writes one finished span as an OTLP Span message.</summary>
internal sealed class SpanEncoder(OtlpSettings settings)
{
    // Never cast System.Diagnostics.ActivityKind. Its numbers differ.
    private const uint InternalKind = 1, ServerKind = 2;
    private const uint ErrorStatus = 2;
    // Sampled, with a parent that is known to be in this process or absent.
    private const uint Flags = 0x101;

    internal void Write(ProtoWriter writer, SpanRecord span)
    {
        writer.Bytes(1, Convert.FromHexString(span.Run.TraceId));
        writer.Bytes(2, Convert.FromHexString(span.SpanId));
        if (span.ParentSpanId != null) writer.Bytes(4, Convert.FromHexString(span.ParentSpanId));
        writer.Text(5, span.Name);
        // Backends show a server span as the operation that they list and chart.
        writer.Varint(6, span.IsJob ? ServerKind : InternalKind);
        writer.Fixed64(7, OtlpRequest.Nanoseconds(span.Start));
        writer.Fixed64(8, OtlpRequest.Nanoseconds(span.End));
        foreach (var (key, value) in span.Attributes) OtlpRequest.Attribute(writer, 9, key, value);
        if (settings.Arguments && span.Arguments != null)
        {
            foreach (var (name, value) in span.Arguments)
                if (value is string text) OtlpRequest.Attribute(writer, 9, Names.ArgumentPrefix + name, text);
        }

        var message = settings.Messages ? span.Fault?.Message : null;
        if (span is { Failed: true, Fault: { } fault } && settings.ExceptionEvents)
        {
            int start = writer.Begin(11);
            writer.Fixed64(1, OtlpRequest.Nanoseconds(fault.Time));
            writer.Text(2, "exception");
            OtlpRequest.Attribute(writer, 3, Names.ExceptionType, fault.Type);
            if (message != null) OtlpRequest.Attribute(writer, 3, Names.ExceptionMessage, message);
            writer.End(start);
        }
        // An absent status means unset. Only the application or its operator may call a span OK.
        if (span.Failed)
        {
            int start = writer.Begin(15);
            if (message != null) writer.Text(2, message);
            writer.Varint(3, ErrorStatus);
            writer.End(start);
        }
        writer.Fixed32(16, Flags);
    }
}
