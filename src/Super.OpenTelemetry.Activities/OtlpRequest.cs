using System.Reflection;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// Messages that every OTLP signal shares. A request holds records of one resource and one scope,
/// with the same field numbers for spans, log records and metrics. See opentelemetry-proto v1.12.0.
/// </summary>
internal static class OtlpRequest
{
    /// <summary>Before compression. The smallest request limit of a common backend is one million bytes.</summary>
    internal const int MaxBytes = 900_000;
    internal const string ScopeName = "M.Super.OpenTelemetry.Activities";
    // Build metadata after the plus sign is not part of a package version.
    internal static readonly string Version = typeof(OtlpRequest).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    /// <summary>
    /// Encode all records in as few requests as the size limit allows. A single record above the
    /// limit gets its own request.
    /// </summary>
    internal static IEnumerable<byte[]> Encode<T>(IReadOnlyCollection<KeyValuePair<string, string>> resource,
        IEnumerable<T> records, Action<ProtoWriter, T> write, int maxBytes = MaxBytes)
    {
        // Every request repeats the resource.
        int room = maxBytes - Envelope(resource, default).Length;
        var encoded = new ProtoWriter();
        foreach (var record in records)
        {
            int before = encoded.Length;
            int start = encoded.Begin(2);
            write(encoded, record);
            encoded.End(start);
            if (before == 0 || encoded.Length <= room) continue;
            yield return Envelope(resource, encoded.Written[..before]);
            encoded.RemoveStart(before);
        }
        if (encoded.Length > 0) yield return Envelope(resource, encoded.Written);
    }

    private static byte[] Envelope(IReadOnlyCollection<KeyValuePair<string, string>> resource, ReadOnlySpan<byte> records)
    {
        var request = new ProtoWriter();
        int group = request.Begin(1);

        int start = request.Begin(1);
        foreach (var (key, value) in resource) Attribute(request, 1, key, value);
        request.End(start);

        int scopeGroup = request.Begin(2);
        start = request.Begin(1);
        request.Text(1, ScopeName);
        request.Text(2, Version);
        request.End(start);
        request.Append(records);
        request.Text(3, TelemetrySchema.Url);
        request.End(scopeGroup);

        request.Text(3, TelemetrySchema.Url);
        request.End(group);
        return request.Written.ToArray();
    }

    /// <summary>Write a string, Boolean, integer or floating-point attribute. False and empty text still need their value field.</summary>
    internal static void Attribute(ProtoWriter writer, int field, string key, object value)
    {
        int attribute = writer.Begin(field);
        writer.Text(1, key);
        int start = writer.Begin(2);
        if (value is bool flag) writer.Varint(2, flag ? 1u : 0u);
        else if (value is int or long) writer.Varint(3, (ulong)Convert.ToInt64(value));
        else if (value is double number) writer.Fixed64(4, (ulong)BitConverter.DoubleToInt64Bits(number));
        else writer.Text(1, (string)value);
        writer.End(start);
        writer.End(attribute);
    }

    internal static ulong Nanoseconds(DateTime utc) => (ulong)(utc - DateTime.UnixEpoch).Ticks * 100;
}
