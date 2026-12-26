using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>Writes one message as an OTLP LogRecord.</summary>
internal static class LogEncoder
{
    internal static void Write(ProtoWriter writer, WorkflowLog message)
    {
        ulong time = OtlpRequest.Nanoseconds(message.Time);
        writer.Fixed64(1, time);
        // An absent number means that the level is unknown.
        if (message.Severity != LogSeverity.Unspecified)
        {
            writer.Varint(2, (ulong)message.Severity);
            writer.Text(3, message.Severity.ToString());
        }
        int body = writer.Begin(5);
        writer.Text(1, message.Text);
        writer.End(body);
        foreach (var (key, value) in message.Attributes) OtlpRequest.Attribute(writer, 6, key, value);
        writer.Fixed32(8, message.Run.Trace.Flags);
        writer.Bytes(9, Convert.FromHexString(message.Run.TraceId));
        if (message.SpanId != null) writer.Bytes(10, Convert.FromHexString(message.SpanId));
        // Super sees the message as it is written, so both times are the same.
        writer.Fixed64(11, time);
    }
}
