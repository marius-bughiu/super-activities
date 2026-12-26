using System.Buffers.Binary;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>Writes one metric with field numbers from metrics.proto of opentelemetry-proto v1.12.0.</summary>
internal sealed class MetricEncoder(bool cumulative)
{
    // A request splits between records only, so one record must be far below the limit for a request.
    private const int RecordBytes = OtlpRequest.MaxBytes / 16;

    /// <summary>Encode everything in as few requests as the size limit allows.</summary>
    internal IEnumerable<byte[]> Encode(IReadOnlyCollection<KeyValuePair<string, string>> resource, IEnumerable<MetricData> metrics) =>
        OtlpRequest.Encode(resource, metrics.SelectMany(Split), Write);

    /// <summary>Encode the points of one metric in parts. A part ends before the point that makes it too large.</summary>
    private IEnumerable<(Instrument Instrument, byte[] Points)> Split(MetricData metric)
    {
        var encoded = new ProtoWriter();
        foreach (var point in metric.Points)
        {
            int before = encoded.Length;
            int start = encoded.Begin(1);
            if (metric.Instrument.Kind == MetricKind.Histogram) Histogram(encoded, metric.Instrument, point);
            else Number(encoded, metric.Instrument, point);
            encoded.End(start);
            if (before == 0 || encoded.Length <= RecordBytes) continue;
            yield return (metric.Instrument, encoded.Written[..before].ToArray());
            encoded.RemoveStart(before);
        }
        if (encoded.Length > 0) yield return (metric.Instrument, encoded.Written.ToArray());
    }

    private void Write(ProtoWriter writer, (Instrument Instrument, byte[] Points) record)
    {
        var (instrument, points) = record;
        writer.Text(1, instrument.Name);
        if (instrument.Description != null) writer.Text(2, instrument.Description);
        if (instrument.Unit != null) writer.Text(3, instrument.Unit);
        int data = writer.Begin(instrument.Kind switch { MetricKind.Gauge => 5, MetricKind.Counter => 7, _ => 9 });
        writer.Append(points);
        // A gauge has no temporality.
        if (instrument.Kind != MetricKind.Gauge) writer.Varint(2, cumulative ? 2u : 1u);
        if (instrument.Kind == MetricKind.Counter) writer.Varint(3, 1);
        writer.End(data);
    }

    private static void Number(ProtoWriter writer, Instrument instrument, MetricPoint point)
    {
        bool gauge = instrument.Kind == MetricKind.Gauge;
        if (!gauge) writer.Fixed64(2, OtlpRequest.Nanoseconds(point.Start));
        writer.Fixed64(3, OtlpRequest.Nanoseconds(point.End));
        writer.Fixed64(4, Bits(gauge ? point.Totals.Last : point.Totals.Sum));
        foreach (var (key, value) in point.Attributes) OtlpRequest.Attribute(writer, 7, key, value);
    }

    private void Histogram(ProtoWriter writer, Instrument instrument, MetricPoint point)
    {
        var totals = point.Totals;
        writer.Fixed64(2, OtlpRequest.Nanoseconds(point.Start));
        writer.Fixed64(3, OtlpRequest.Nanoseconds(point.End));
        writer.Fixed64(4, (ulong)totals.Count);
        // Backends treat this sum as a counter, which negative values would break.
        if (totals.Count == 0 || totals.Min >= 0) writer.Fixed64(5, Bits(totals.Sum));
        Packed(writer, 6, totals.Buckets, static count => (ulong)count);
        Packed(writer, 7, instrument.Bounds, Bits);
        foreach (var (key, value) in point.Attributes) OtlpRequest.Attribute(writer, 9, key, value);
        // The extremes of a cumulative series would describe the time since its start.
        if (cumulative || totals.Count == 0) return;
        writer.Fixed64(11, Bits(totals.Min));
        writer.Fixed64(12, Bits(totals.Max));
    }

    private static void Packed<T>(ProtoWriter writer, int field, T[] values, Func<T, ulong> bits)
    {
        var bytes = new byte[values.Length * sizeof(ulong)];
        for (int i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(i * sizeof(ulong)), bits(values[i]));
        writer.Bytes(field, bytes);
    }

    private static ulong Bits(double value) => (ulong)BitConverter.DoubleToInt64Bits(value);
}
