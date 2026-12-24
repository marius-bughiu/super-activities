using Google.Protobuf;
using Super.Extensions;
using Xunit;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.OpenTelemetry.Activities.Tests;

public sealed class EncoderTests
{
    private static readonly DateTime Start = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234567);
    private static readonly RunContext Run = new(Guid.NewGuid(), new(), ValueRedaction.Default);
    private static readonly KeyValuePair<string, string>[] Resource = [new("service.name", "orders"), new("empty", "")];

    private static SpanRecord Span(string name = "Step", string? parent = "00f067aa0ba902b7") =>
        new(Run, "b7ad6b7169203331", parent, name, Start, Start.AddTicks(1));

    private static byte[][] Encode(IEnumerable<SpanRecord> spans, params (string Name, string Value)[] variables)
    {
        var settings = SettingsTests.Read([("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:4318"), .. variables])!;
        return OtlpRequest.Encode(Resource, spans, new SpanEncoder(settings).Write).ToArray();
    }

    private static ReceivedSpan Decode(SpanRecord span, params (string Name, string Value)[] variables) =>
        Assert.Single(ReceivedSpan.Read(Assert.Single(Encode([span], variables))));

    [Fact]
    public void ThePackageUsesOnlyLibrariesThatEveryExecutorAlreadyHas()
    {
        // An executor loads one copy of each library. A request for a newer one fails the job's telemetry.
        // tools/robot-checks/binding repeats this check with real processes on each runtime.
        Assert.All(typeof(SpanEncoder).Assembly.GetReferencedAssemblies(), reference =>
        {
            var name = reference.Name!;
            // Coverlet injects a reference to the .NET Standard facade.
            Assert.True(name is "netstandard" || name.Split('.')[0] is "System" or "Super" or "UiPath", name);
            // The target framework is net6.0. A NuGet copy of a framework library has a higher version.
            if (name.StartsWith("System.", StringComparison.Ordinal))
                Assert.True(reference.Version <= new Version(6, 0, 0, 0), reference.FullName);
        });
    }

    [Fact]
    public void AnActivitySpanKeepsEveryField()
    {
        var span = Decode(Span() with
        {
            Failed = true,
            Attributes = [new("text", "value"), new("blank", ""), new("yes", true), new("no", false), new("part", 2), new("count", 5_000_000_000)],
            Fault = new("System.IO.IOException", FaultKind.System, Start.AddTicks(1), false, "Disk full"),
            Arguments = new Dictionary<string, object?> { ["Path"] = "C:\\in", ["Count"] = 3, ["Missing"] = null },
        }, ("SUPER_OPENTELEMETRY_CAPTURE_ARGUMENTS", "true"), ("SUPER_OPENTELEMETRY_CAPTURE_EXCEPTION_MESSAGES", "true"));

        Assert.Equal(Run.TraceId, span.TraceId);
        Assert.Equal("b7ad6b7169203331", span.Id);
        Assert.Equal("00f067aa0ba902b7", span.ParentId);
        Assert.Equal("Step", span.Name);
        Assert.Equal(1, span.Kind);
        // Workflow records use ticks of 100 nanoseconds. 1767323045 is the start in Unix seconds.
        Assert.Equal(1767323045_123456700ul, span.Start);
        Assert.Equal(1767323045_123456800ul, span.End);
        // Sampled with a random trace ID, and a parent in the same process.
        Assert.Equal(0x103u, span.Flags);
        Assert.Equal(new() { ["text"] = "value", ["blank"] = "", ["yes"] = true, ["no"] = false, ["part"] = 2L, ["count"] = 5_000_000_000, [Names.ArgumentPrefix + "Path"] = "C:\\in" },
            span.Attributes);
        Assert.Equal((2, "Disk full"), (span.Status, span.StatusMessage));
        var fault = Assert.Single(span.Events);
        Assert.Equal("exception", fault.Get<string>("name"));
        Assert.Equal(span.End, fault.Get<ulong>("time_unix_nano"));
        Assert.Equal(new() { ["exception.type"] = "System.IO.IOException", ["exception.message"] = "Disk full" }, fault.Attributes);

        Assert.Equal(new() { ["service.name"] = "orders", ["empty"] = "" }, span.Resource);
        Assert.Equal("M.Super.OpenTelemetry.Activities", span.Scope.Get<string>("name"));
        Assert.Matches(@"^\d+\.\d+\.\d+[^+]*$", span.Scope.Get<string>("version"));
        Assert.Equal((TelemetrySchema.Url, TelemetrySchema.Url), span.SchemaUrls);
    }

    [Fact]
    public void AJobSpanIsAServerSpanWithoutParentOrStatus()
    {
        var span = Decode(Span("Orders", parent: null) with { IsJob = true, Kind = SpanKind.Server });
        Assert.Null(span.ParentId);
        Assert.Equal(2, span.Kind);
        Assert.False(span.HasStatus);
        Assert.Empty(span.Events);
    }

    [Fact]
    public void SensitiveTextNeedsItsOwnSwitch()
    {
        var record = Span() with
        {
            Failed = true,
            Fault = new("System.Exception", FaultKind.System, Start, Message: "private"),
            Arguments = new Dictionary<string, object?> { ["Name"] = "private" },
        };
        var span = Decode(record);
        Assert.Empty(span.Attributes);
        Assert.Equal((2, null), (span.Status, span.StatusMessage));
        Assert.Equal(new() { ["exception.type"] = "System.Exception" }, Assert.Single(span.Events).Attributes);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("logs", 0)]
    [InlineData("LOGS", 0)]
    [InlineData("logs/dup", 1)]
    [InlineData("logs/dup, logs", 1)]
    [InlineData("other", 1)]
    public void TheStandardOptInDecidesOnExceptionEvents(string? value, int events)
    {
        var record = Span() with { Failed = true, Fault = new("System.Exception", FaultKind.System, Start) };
        var span = value == null ? Decode(record) : Decode(record, ("OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN", value));
        Assert.Equal(events, span.Events.Length);
        Assert.Equal(2, span.Status);
        // The activity recovered by itself. An exception that is no error of this span has no event.
        Assert.Empty(Decode(record with { Failed = false }).Events);
    }

    [Fact]
    public void NamesAreValidUtf8()
    {
        Assert.Equal("Größe 漢字 🚀", Decode(Span("Größe 漢字 🚀")).Name);
        // The decoder rejects invalid UTF-8. Attribute arguments cannot carry this string.
        Assert.Equal("half \ufffd character", Decode(Span("half \ud83d character")).Name);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(16_383)]
    [InlineData(16_384)]
    [InlineData(2_097_151)]
    [InlineData(2_097_152)]
    public void NestedMessagesHaveTheSameBytesAsGooglesWriter(int size)
    {
        byte[] content = new byte[size];
        var writer = new ProtoWriter();
        writer.Varint(1, ulong.MaxValue);
        int outer = writer.Begin(2), inner = writer.Begin(300);
        writer.Append(content);
        writer.End(inner);
        writer.Fixed32(4, 5);
        writer.End(outer);
        writer.Fixed64(16, 6);

        using var nested = new MemoryStream();
        Write(nested, output =>
        {
            output.WriteTag(300, WireFormat.WireType.LengthDelimited);
            output.WriteBytes(ByteString.CopyFrom(content));
            output.WriteTag(4, WireFormat.WireType.Fixed32);
            output.WriteFixed32(5);
        });
        using var expected = new MemoryStream();
        Write(expected, output =>
        {
            output.WriteTag(1, WireFormat.WireType.Varint);
            output.WriteUInt64(ulong.MaxValue);
            output.WriteTag(2, WireFormat.WireType.LengthDelimited);
            output.WriteBytes(ByteString.CopyFrom(nested.ToArray()));
            output.WriteTag(16, WireFormat.WireType.Fixed64);
            output.WriteFixed64(6);
        });
        Assert.Equal(expected.ToArray(), writer.Written.ToArray());
    }

    [Fact]
    public void RequestsStayBelowOneMegabyte()
    {
        SpanRecord Sized(int i, int size) => Span($"{i}") with { Attributes = [new("text", new string('x', size))] };
        // Almost 90 small spans fit in a request. The large one does not share its own.
        var spans = Enumerable.Range(0, 300).Select(i => Sized(i, i == 200 ? 1_500_000 : 10_000)).ToArray();
        var requests = Encode(spans);

        var names = requests.Select(request => ReceivedSpan.Read(request).Select(span => int.Parse(span.Name)).ToArray()).ToArray();
        Assert.Equal(Enumerable.Range(0, 300), names.SelectMany(static name => name));
        Assert.Equal([200], Assert.Single(names, name => name.Contains(200)));
        Assert.Equal(6, requests.Length);
        Assert.All(requests.Where((_, i) => !names[i].Contains(200)), request => Assert.InRange(request.Length, 1, 1_000_000));
        Assert.All(requests, request => Assert.Equal("orders", ReceivedSpan.Read(request).First().Resource["service.name"]));
        Assert.Empty(Encode([]));
    }

    [Theory]
    [InlineData(400_000)]
    [InlineData(1_000_000)]
    public void ALongResourceLeavesLessRoomForSpans(int size)
    {
        KeyValuePair<string, string>[] resource = [new("service.name", "orders"), new("note", new string('x', size))];
        var settings = SettingsTests.Read([("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:4318")])!;
        var spans = Enumerable.Range(0, 20).Select(i => Span($"{i}") with { Attributes = [new("text", new string('x', 100_000))] });
        var requests = OtlpRequest.Encode(resource, spans, new SpanEncoder(settings).Write).ToArray();

        Assert.Equal(Enumerable.Range(0, 20), requests.SelectMany(request => ReceivedSpan.Read(request)).Select(span => int.Parse(span.Name)));
        // A resource above the limit leaves one span per request.
        Assert.Equal(size > 900_000 ? 20 : 5, requests.Length);
        if (size < 900_000) Assert.All(requests, request => Assert.InRange(request.Length, 1, 900_000));
    }

    [Fact]
    public void RepliesReportRejectedRecords()
    {
        static byte[] Reply(long rejected, string? message) => Response(output =>
        {
            if (rejected != 0)
            {
                output.WriteTag(1, WireFormat.WireType.Varint);
                output.WriteInt64(rejected);
            }
            if (message == null) return;
            output.WriteTag(2, WireFormat.WireType.LengthDelimited);
            output.WriteString(message);
        });

        static long? Rejected(ReadOnlySpan<byte> body) => OtlpReply.TryRead(body, out long count) ? count : null;

        Assert.Equal(12345, Rejected(Reply(12345, "too old")));
        Assert.Equal(1, Rejected(Reply(1, null)));
        // A message without a count is a warning about an accepted request.
        Assert.Equal(0, Rejected(Reply(0, "slow down")));
        Assert.Equal(0, Rejected(Reply(-1, null)));
        Assert.Equal(0, Rejected([]));
        Assert.Null(Rejected("""{"partialSuccess":{"rejectedSpans":"3"}}"""u8));

        // A later version can add fields of any wire type.
        var extended = Response(output =>
        {
            output.WriteTag(9, WireFormat.WireType.Fixed64);
            output.WriteFixed64(1);
            output.WriteTag(8, WireFormat.WireType.Fixed32);
            output.WriteFixed32(1);
            output.WriteTag(1, WireFormat.WireType.Varint);
            output.WriteInt64(7);
        });
        Assert.Equal(7, Rejected(extended));
        for (int length = 1; length < extended.Length; length++) Assert.Null(Rejected(extended.AsSpan(0, length)));
        // Half a field after a valid count makes the whole message doubtful.
        Assert.Null(Rejected(Response(output =>
        {
            output.WriteTag(1, WireFormat.WireType.Varint);
            output.WriteInt64(7);
            output.WriteRawTag(0xFF);
        })));

        // Protobuf merges repeated messages. A later one without a count does not take the count back.
        Assert.Equal(5, Rejected([.. Reply(5, "too old"), .. Reply(0, "slow down")]));
        Assert.Equal(7, Rejected([.. Reply(5, null), .. Reply(7, null)]));
        Assert.Null(Rejected([.. Reply(5, null), 0x0A]));
        // No field has the number zero or one above 29 bits.
        Assert.Null(Rejected([0x00, 0x00]));
        Assert.Null(Rejected([.. Reply(5, null), 0x02, 0x00]));
        Assert.Null(Rejected(Response(output => output.WriteRawTag(0x00, 0x00))));
        Assert.Null(Rejected([0x80, 0x80, 0x80, 0x80, 0x10, 0x01]));
    }

    /// <summary>An ExportTraceServiceResponse with the given partial success, by Google's writer.</summary>
    internal static byte[] Response(Action<CodedOutputStream> partialSuccess)
    {
        using var content = new MemoryStream();
        Write(content, partialSuccess);
        using var response = new MemoryStream();
        Write(response, output =>
        {
            output.WriteTag(1, WireFormat.WireType.LengthDelimited);
            output.WriteBytes(ByteString.CopyFrom(content.ToArray()));
        });
        return response.ToArray();
    }

    private static void Write(Stream stream, Action<CodedOutputStream> write)
    {
        var output = new CodedOutputStream(stream);
        write(output);
        output.Flush();
    }
}
