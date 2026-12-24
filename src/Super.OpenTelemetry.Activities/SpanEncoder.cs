using Super.Extensions;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.OpenTelemetry.Activities;

/// <summary>Writes one finished span as an OTLP Span message.</summary>
internal sealed class SpanEncoder(OtlpSettings settings)
{
    private const uint ErrorStatus = 2;
    // The low byte holds the W3C flags. These say whether the parent or the linked span is in another process.
    private const uint HasIsRemote = 0x100, IsRemote = 0x200;

    internal void Write(ProtoWriter writer, SpanRecord span)
    {
        writer.Bytes(1, Convert.FromHexString(span.TraceId));
        writer.Bytes(2, Convert.FromHexString(span.SpanId));
        // Trace state belongs to the whole trace and passes through unchanged.
        if (span.Run.Trace.Parent?.TraceState is { } state) writer.Text(3, state);
        if (span.ParentSpanId != null) writer.Bytes(4, Convert.FromHexString(span.ParentSpanId));
        writer.Text(5, span.Name);
        // The protocol starts at one, because zero means that a sender does not know the kind.
        writer.Varint(6, (ulong)span.Kind + 1);
        writer.Fixed64(7, OtlpRequest.Nanoseconds(span.Start));
        writer.Fixed64(8, OtlpRequest.Nanoseconds(span.End));
        foreach (var (key, value) in span.Attributes) OtlpRequest.Attribute(writer, 9, key, value);
        if (settings.Arguments && span.Arguments != null)
        {
            foreach (var (name, value) in span.Arguments)
                if (value is string text) OtlpRequest.Attribute(writer, 9, Names.ArgumentPrefix + name, text);
        }

        var message = settings.Messages ? span.Fault?.Message : null;
        if (span is { Failed: true, Fault: { } fault }) Exception(writer, fault, []);
        foreach (var item in span.Events)
        {
            if (item.Exception is { } recorded) Exception(writer, recorded, item.Attributes);
            else Event(writer, item.Time, item.Name, item.Attributes);
        }
        foreach (var link in span.Links)
        {
            int start = writer.Begin(13);
            writer.Bytes(1, Convert.FromHexString(link.Context.TraceId));
            writer.Bytes(2, Convert.FromHexString(link.Context.SpanId));
            if (link.Context.TraceState is { } linked) writer.Text(3, linked);
            if (link.MessageId is { } id) OtlpRequest.Attribute(writer, 4, Names.MessagingMessageId, id);
            writer.Fixed32(6, HasIsRemote | IsRemote | link.Context.Flags);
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
        bool remote = span.IsJob && span.ParentSpanId != null;
        writer.Fixed32(16, HasIsRemote | (remote ? IsRemote : 0) | span.Run.Trace.Flags);
    }

    // The operator can move all exceptions from spans to logs.
    private void Exception(ProtoWriter writer, SpanFault fault, IEnumerable<KeyValuePair<string, object>> attributes)
    {
        if (!settings.ExceptionEvents) return;
        var own = new List<KeyValuePair<string, object>> { new(Names.ExceptionType, fault.Type) };
        if (settings.Messages && fault.Message != null) own.Add(new(Names.ExceptionMessage, fault.Message));
        Event(writer, fault.Time, "exception", own.Concat(attributes));
    }

    private static void Event(ProtoWriter writer, DateTime time, string name, IEnumerable<KeyValuePair<string, object>> attributes)
    {
        int start = writer.Begin(11);
        writer.Fixed64(1, OtlpRequest.Nanoseconds(time));
        writer.Text(2, name);
        foreach (var (key, value) in attributes) OtlpRequest.Attribute(writer, 3, key, value);
        writer.End(start);
    }
}
