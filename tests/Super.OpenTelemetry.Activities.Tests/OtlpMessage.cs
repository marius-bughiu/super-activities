using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Google.Protobuf;
using Xunit;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>
/// Decodes OTLP traces, metrics and logs with the names, numbers and types of the official definitions. Google's reader
/// handles the protobuf format. Shares no code or constant with the encoder. An unknown field or a
/// wrong wire type fails the test.
/// </summary>
internal sealed class OtlpMessage
{
    // From opentelemetry/proto in opentelemetry-proto v1.12.0, commit
    // ecc4a208ffff407fe3d29740ae7cc7f998e4a9d0. An asterisk marks a repeated field, and
    // a plus sign one whose numbers follow each other in one block.
    private const string Definitions = """
        ExportTraceServiceRequest: 1 resource_spans ResourceSpans*
        ResourceSpans: 1 resource Resource, 2 scope_spans ScopeSpans*, 3 schema_url string
        Resource: 1 attributes KeyValue*, 2 dropped_attributes_count uint32
        ScopeSpans: 1 scope InstrumentationScope, 2 spans Span*, 3 schema_url string
        InstrumentationScope: 1 name string, 2 version string, 3 attributes KeyValue*, 4 dropped_attributes_count uint32
        Span: 1 trace_id bytes, 2 span_id bytes, 3 trace_state string, 4 parent_span_id bytes, 5 name string, 6 kind enum, 7 start_time_unix_nano fixed64, 8 end_time_unix_nano fixed64, 9 attributes KeyValue*, 10 dropped_attributes_count uint32, 11 events Event*, 12 dropped_events_count uint32, 13 links Link*, 14 dropped_links_count uint32, 15 status Status, 16 flags fixed32, 17 type string
        Event: 1 time_unix_nano fixed64, 2 name string, 3 attributes KeyValue*, 4 dropped_attributes_count uint32
        Link: 1 trace_id bytes, 2 span_id bytes, 3 trace_state string, 4 attributes KeyValue*, 5 dropped_attributes_count uint32, 6 flags fixed32
        Status: 2 message string, 3 code enum
        ExportMetricsServiceRequest: 1 resource_metrics ResourceMetrics*
        ResourceMetrics: 1 resource Resource, 2 scope_metrics ScopeMetrics*, 3 schema_url string
        ScopeMetrics: 1 scope InstrumentationScope, 2 metrics Metric*, 3 schema_url string
        Metric: 1 name string, 2 description string, 3 unit string, 5 gauge Gauge, 7 sum Sum, 9 histogram Histogram
        Gauge: 1 data_points NumberDataPoint*
        Sum: 1 data_points NumberDataPoint*, 2 aggregation_temporality enum, 3 is_monotonic bool
        Histogram: 1 data_points HistogramDataPoint*, 2 aggregation_temporality enum
        NumberDataPoint: 2 start_time_unix_nano fixed64, 3 time_unix_nano fixed64, 4 as_double double, 7 attributes KeyValue*, 8 flags uint32
        HistogramDataPoint: 2 start_time_unix_nano fixed64, 3 time_unix_nano fixed64, 4 count fixed64, 5 sum double, 6 bucket_counts fixed64+, 7 explicit_bounds double+, 9 attributes KeyValue*, 10 flags uint32, 11 min double, 12 max double
        ExportLogsServiceRequest: 1 resource_logs ResourceLogs*
        ResourceLogs: 1 resource Resource, 2 scope_logs ScopeLogs*, 3 schema_url string
        ScopeLogs: 1 scope InstrumentationScope, 2 log_records LogRecord*, 3 schema_url string
        LogRecord: 1 time_unix_nano fixed64, 2 severity_number enum, 3 severity_text string, 5 body AnyValue, 6 attributes KeyValue*, 7 dropped_attributes_count uint32, 8 flags fixed32, 9 trace_id bytes, 10 span_id bytes, 11 observed_time_unix_nano fixed64, 12 event_name string
        KeyValue: 1 key string, 2 value AnyValue
        AnyValue: 1 string_value string, 2 bool_value bool, 3 int_value int64, 4 double_value double, 5 array_value ArrayValue, 6 kvlist_value KeyValueList, 7 bytes_value bytes
        ArrayValue: 1 values AnyValue*
        KeyValueList: 1 values KeyValue*
        """;

    private static readonly Dictionary<(string Message, int Number), (string Name, string Type, bool Repeated)> Fields =
        Definitions.Split('\n').Select(static line => line.Split(": ")).SelectMany(static line => line[1].Split(", ")
            .Select(field => field.Split(' ')).Select(field => (Key: (line[0], int.Parse(field[0])),
                Value: (field[1], field[2].TrimEnd('*'), field[2].EndsWith('*')))))
            .ToDictionary(static field => field.Key, static field => field.Value);

    private static readonly UTF8Encoding Utf8 = new(false, throwOnInvalidBytes: true);
    private readonly List<KeyValuePair<string, object>> _values = [];

    internal static OtlpMessage Decode(string type, byte[] body)
    {
        var message = new OtlpMessage();
        var input = new CodedInputStream(body);
        for (uint tag; (tag = input.ReadTag()) != 0;)
        {
            var (name, kind, repeated) = Fields[(type, WireFormat.GetTagFieldNumber(tag))];
            Assert.True(repeated || !message.Has(name), $"{type}.{name} appears twice");
            var (wire, value) = kind switch
            {
                "fixed64+" => (WireFormat.WireType.LengthDelimited, Packed(input.ReadBytes(), static item => item.ReadFixed64())),
                "double+" => (WireFormat.WireType.LengthDelimited, Packed(input.ReadBytes(), static item => item.ReadDouble())),
                "uint32" => (WireFormat.WireType.Varint, (object)input.ReadUInt32()),
                "int64" => (WireFormat.WireType.Varint, input.ReadInt64()),
                "bool" => (WireFormat.WireType.Varint, input.ReadBool()),
                "enum" => (WireFormat.WireType.Varint, input.ReadEnum()),
                "fixed32" => (WireFormat.WireType.Fixed32, input.ReadFixed32()),
                "fixed64" => (WireFormat.WireType.Fixed64, input.ReadFixed64()),
                "double" => (WireFormat.WireType.Fixed64, input.ReadDouble()),
                "string" => (WireFormat.WireType.LengthDelimited, Utf8.GetString(input.ReadBytes().Span)),
                "bytes" => (WireFormat.WireType.LengthDelimited, input.ReadBytes().ToByteArray()),
                _ => (WireFormat.WireType.LengthDelimited, Decode(kind, input.ReadBytes().ToByteArray())),
            };
            Assert.Equal(wire, WireFormat.GetTagWireType(tag));
            message._values.Add(new(name, value));
        }
        return message;
    }

    private static object Packed<T>(ByteString block, Func<CodedInputStream, T> read)
    {
        var values = new List<T>();
        for (var input = block.CreateCodedInput(); !input.IsAtEnd;) values.Add(read(input));
        return values.ToArray();
    }

    /// <summary>Read the JSON form of a message. It names the fields, so it does not depend on their numbers.</summary>
    internal static OtlpMessage Decode(string type, JsonElement json)
    {
        var fields = Fields.Where(field => field.Key.Message == type).Select(static field => field.Value)
            .ToDictionary(static field => Regex.Replace(field.Name, "_(.)", static match => match.Groups[1].Value.ToUpperInvariant()));
        var message = new OtlpMessage();
        foreach (var property in json.EnumerateObject())
        {
            var (name, kind, repeated) = fields[property.Name];
            foreach (var item in repeated ? property.Value.EnumerateArray().ToArray() : [property.Value])
                message._values.Add(new(name, kind switch
                {
                    // Long integers are strings in this format and IDs are hexadecimal.
                    "uint32" or "fixed32" => item.GetUInt32(),
                    "int64" => long.Parse(item.GetString()!),
                    "fixed64" => ulong.Parse(item.GetString()!),
                    "bool" => item.GetBoolean(),
                    "enum" => item.GetInt32(),
                    "double" => item.GetDouble(),
                    "string" => item.GetString()!,
                    "bytes" => Convert.FromHexString(item.GetString()!),
                    _ => Decode(kind, item),
                }));
        }
        return message;
    }

    internal bool Has(string name) => _values.Any(value => value.Key == name);

    /// <summary>The value of a field that is not repeated, or the type's default if it is absent.</summary>
    internal T? Get<T>(string name) =>
        _values.SingleOrDefault(value => value.Key == name).Value is { } value ? (T)value : default;

    internal IEnumerable<OtlpMessage> All(string name) =>
        _values.Where(value => value.Key == name).Select(static value => (OtlpMessage)value.Value);

    /// <summary>Attributes by key. A repeated key or a value without a type fails the test.</summary>
    internal Dictionary<string, object> Attributes => All("attributes").ToDictionary(
        static pair => pair.Get<string>("key")!, static pair => Assert.Single(pair.Get<OtlpMessage>("value")!._values).Value);
}

/// <summary>One decoded span with the resource and the scope that enclose it.</summary>
internal sealed class ReceivedSpan(OtlpMessage group, OtlpMessage scope, OtlpMessage span)
{
    internal string TraceId => Hex(span.Get<byte[]>("trace_id"))!;
    internal string Id => Hex(span.Get<byte[]>("span_id"))!;
    internal string? ParentId => Hex(span.Get<byte[]>("parent_span_id"));
    internal string Name => span.Get<string>("name")!;
    internal int Kind => span.Get<int>("kind");
    internal ulong Start => span.Get<ulong>("start_time_unix_nano");
    internal ulong End => span.Get<ulong>("end_time_unix_nano");
    internal uint Flags => span.Get<uint>("flags");
    internal bool HasStatus => span.Has("status");
    internal int Status => span.Get<OtlpMessage>("status")?.Get<int>("code") ?? 0;
    internal string? StatusMessage => span.Get<OtlpMessage>("status")?.Get<string>("message");
    internal Dictionary<string, object> Attributes => span.Attributes;
    internal string? TraceState => span.Get<string>("trace_state");
    internal SpanReference[] Links => span.All("links").Select(static link => new SpanReference(
        Hex(link.Get<byte[]>("trace_id"))!, Hex(link.Get<byte[]>("span_id"))!, link.Get<string>("trace_state"),
        link.Get<uint>("flags"), link.Attributes)).ToArray();
    internal OtlpMessage[] Events => span.All("events").ToArray();
    internal Dictionary<string, object> Resource => group.Get<OtlpMessage>("resource")!.Attributes;
    internal OtlpMessage Scope => scope.Get<OtlpMessage>("scope")!;
    internal (string? Resource, string? Scope) SchemaUrls => (group.Get<string>("schema_url"), scope.Get<string>("schema_url"));

    internal static IEnumerable<ReceivedSpan> Read(byte[] body) =>
        Read(OtlpMessage.Decode("ExportTraceServiceRequest", body));

    internal static IEnumerable<ReceivedSpan> Read(OtlpMessage request) =>
        from resourceSpans in request.All("resource_spans")
        from scopeSpans in resourceSpans.All("scope_spans")
        from span in scopeSpans.All("spans")
        select new ReceivedSpan(resourceSpans, scopeSpans, span);

    private static string? Hex(byte[]? value) => value == null ? null : Convert.ToHexString(value).ToLowerInvariant();
}

internal sealed record SpanReference(string TraceId, string SpanId, string? TraceState, uint Flags,
    Dictionary<string, object> Attributes);

/// <summary>One decoded log record with the resource and the scope that enclose it.</summary>
internal sealed class ReceivedLog(OtlpMessage group, OtlpMessage scope, OtlpMessage log)
{
    internal string TraceId => Convert.ToHexString(log.Get<byte[]>("trace_id")!).ToLowerInvariant();
    internal string? SpanId => log.Get<byte[]>("span_id") is { } id ? Convert.ToHexString(id).ToLowerInvariant() : null;
    internal uint Flags => log.Get<uint>("flags");
    internal ulong Time => log.Get<ulong>("time_unix_nano");
    internal ulong Observed => log.Get<ulong>("observed_time_unix_nano");
    internal int Severity => log.Get<int>("severity_number");
    internal string? Level => log.Get<string>("severity_text");
    internal string Text => log.Get<OtlpMessage>("body")!.Get<string>("string_value")!;
    internal Dictionary<string, object> Attributes => log.Attributes;
    internal Dictionary<string, object> Resource => group.Get<OtlpMessage>("resource")!.Attributes;
    internal string? ScopeName => scope.Get<OtlpMessage>("scope")!.Get<string>("name");
    internal (string? Resource, string? Scope) SchemaUrls => (group.Get<string>("schema_url"), scope.Get<string>("schema_url"));

    internal static IEnumerable<ReceivedLog> Read(byte[] body) => Read(OtlpMessage.Decode("ExportLogsServiceRequest", body));

    internal static IEnumerable<ReceivedLog> Read(OtlpMessage request) =>
        from resourceLogs in request.All("resource_logs")
        from scopeLogs in resourceLogs.All("scope_logs")
        from log in scopeLogs.All("log_records")
        select new ReceivedLog(resourceLogs, scopeLogs, log);
}

/// <summary>One decoded data point with everything that encloses it.</summary>
internal sealed class ReceivedPoint(OtlpMessage group, OtlpMessage metric, OtlpMessage data, OtlpMessage point)
{
    internal string Name => metric.Get<string>("name")!;
    internal string? Unit => metric.Get<string>("unit");
    internal string Kind => metric.Has("gauge") ? "gauge" : metric.Has("sum") ? "sum" : "histogram";
    /// <summary>1 is delta and 2 is cumulative.</summary>
    internal int Temporality => data.Get<int>("aggregation_temporality");
    internal bool Monotonic => data.Get<bool>("is_monotonic");
    internal ulong Start => point.Get<ulong>("start_time_unix_nano");
    internal ulong Time => point.Get<ulong>("time_unix_nano");
    internal double Value => point.Get<double>("as_double");
    internal ulong Count => point.Get<ulong>("count");
    internal double? Sum => point.Has("sum") ? point.Get<double>("sum") : null;
    internal (double Min, double Max)? Range => point.Has("min") ? (point.Get<double>("min"), point.Get<double>("max")) : null;
    internal ulong[] Buckets => point.Get<ulong[]>("bucket_counts") ?? [];
    internal double[] Bounds => point.Get<double[]>("explicit_bounds") ?? [];
    internal Dictionary<string, object> Attributes => point.Attributes;
    internal Dictionary<string, object> Resource => group.Get<OtlpMessage>("resource")!.Attributes;
    internal string? SchemaUrl => group.Get<string>("schema_url");
    /// <summary>The first point of a cumulative series, which is a zero.</summary>
    internal bool IsBaseline => Kind != "gauge" && Start == Time;

    internal static IEnumerable<ReceivedPoint> Read(byte[] body) =>
        from resourceMetrics in OtlpMessage.Decode("ExportMetricsServiceRequest", body).All("resource_metrics")
        from scopeMetrics in resourceMetrics.All("scope_metrics")
        from metric in scopeMetrics.All("metrics")
        let data = Assert.Single(new[] { "gauge", "sum", "histogram" }, metric.Has) is var kind ? metric.Get<OtlpMessage>(kind)! : null
        from point in data.All("data_points")
        select new ReceivedPoint(resourceMetrics, metric, data, point);
}
