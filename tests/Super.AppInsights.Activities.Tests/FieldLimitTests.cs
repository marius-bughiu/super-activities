using System.Activities;
using System.Activities.Statements;
using Super.Extensions;
using Super.OpenTelemetry.Activities;
using Xunit;
using static Super.AppInsights.Activities.Tests.TransactionJob;
using Names = Super.Extensions.TelemetryConventions;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.AppInsights.Activities.Tests;

/// <summary>What Azure Monitor would cut or drop arrives shortened, with a marker and the original length.</summary>
public sealed class FieldLimitTests
{
    private const string Prefix = TelemetrySchema.Prefix;
    private static string Text(int length) => string.Concat(Enumerable.Repeat("0123456789", length / 10));
    private static string Marker(int length) => $"...[truncated, {length} chars]";

    private static Received[] Send(Action<AzureMonitorEventSink> send)
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink($"InstrumentationKey={Guid.NewGuid()}", null, null, receiver.Transport);
        send(sender);
        sender.Flush();
        return receiver.Events.Select(item => Received.Parse(item.GetRawText())).Where(item => item.Kind != "MetricData").ToArray();
    }

    private static Received SendEvent(string name, Dictionary<string, string> properties, int shortened, TelemetryOrigin? origin = null)
        => Assert.Single(Send(sender => Assert.Equal(shortened, sender.TrackEvent(name, properties, null, origin))));

    private static string Summary(TransactionJob job) =>
        Assert.Single(job.Robot.Log, entry => entry.Message.Contains("Super run summary")).Message;

    [Theory]
    [InlineData(0, 1024 + 27)]
    [InlineData(50_000, FieldLimits.Value)]
    public async Task AnArgumentOf10000CharactersArrivesWithTheMarkerAndItsLength(int projectLimit, int arrives)
    {
        var job = new TransactionJob();
        job.Settings[AppInsightsSettingKeys.CaptureArguments] = true;
        if (projectLimit > 0) job.Settings[SuperExtensionsSettingKeys.MaxValueLength] = projectLimit;
        var text = Text(10_000);
        var items = await job.Run(Workflow(new Super.TestFixtures.WriteMessage { DisplayName = "Save", Message = text }));

        var step = Assert.Single(items, item => item.Kind == "RemoteDependencyData" && item.Name == "Save");
        var sent = step[Names.ArgumentPrefix + "Message"]!;
        Assert.Equal(arrives, sent.Length);
        Assert.EndsWith(Marker(10_000), sent);
        Assert.StartsWith(sent[..^Marker(10_000).Length], text);
        Assert.Equal("10000", step[Names.ArgumentPrefix + "Message.length"]);
        Assert.Contains("pending=0 truncated=1)", Summary(job));
        Assert.Empty(job.Robot.Problems);
    }

    [Fact]
    public async Task ShortFieldsArriveUnchangedAndAreNotCounted()
    {
        var job = new TransactionJob();
        job.Settings[AppInsightsSettingKeys.CaptureArguments] = true;
        var items = await job.Run(Workflow(Work("Save"), new TrackEvent { EventName = "Saved", EventProperties = { ["Order"] = new InArgument<string>("42") } }));
        Assert.All(items, item => Assert.DoesNotContain(".length", item.Raw));
        Assert.DoesNotContain("truncated", Summary(job));
        Assert.DoesNotContain(job.Robot.Log, entry => entry.Message.Contains("SUPER-D031"));
    }

    [Fact]
    public async Task ALegacyEventHasTheSameLimits()
    {
        var job = new TransactionJob();
        job.Settings[AppInsightsSettingKeys.CaptureArguments] = true;
        job.Settings[AppInsightsSettingKeys.LegacyEvents] = true;
        job.Settings[SuperExtensionsSettingKeys.MaxValueLength] = 50_000;
        var items = await job.Run(Workflow(new Super.TestFixtures.WriteMessage { DisplayName = "Save", Message = Text(10_000) }));
        var item = Assert.Single(items, item => item.Kind == "EventData" && item["ActivityName"] == "Save");
        Assert.Equal((8192, "10000"), (item["Arg.Message"]!.Length, item["Arg.Message.length"]));
        // The dependency and the event.
        Assert.Contains("truncated=2)", Summary(job));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADisabledSinkSendsAndReportsNothing(bool initialized)
    {
        var job = new TransactionJob();
        job.Settings[AppInsightsSettingKeys.Enabled] = false;
        var items = await job.Run(new Sequence
        {
            Activities = { initialized ? Initialize() : new Sequence(), new TrackEvent { EventName = Text(600) } },
        });
        Assert.Empty(items);
        Assert.DoesNotContain(job.Robot.Log, entry => entry.Message.Contains("truncated="));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TrackEventReportsShortenedFieldsOncePerRun(bool initialized)
    {
        TrackEvent Event(string name) => new()
        {
            EventName = name,
            EventProperties =
            {
                ["Body"] = new InArgument<string>(Text(10_000)),
                [Text(150) + "a"] = new InArgument<string>("first"),
                [Text(150) + "b"] = new InArgument<string>("second"),
            },
        };
        var job = new TransactionJob();
        var items = await job.Run(new Sequence
        {
            Activities = { initialized ? Initialize() : new Sequence(), Event("Placed"), Event(Text(600)) },
        });

        var events = items.Where(item => item.Kind == "EventData").ToArray();
        Assert.Equal(2, events.Length);
        Assert.All(events, item =>
        {
            Assert.EndsWith(Marker(10_000), item["Body"]);
            Assert.Equal("10000", item["Body.length"]);
            var keys = item.Data.GetProperty("properties").EnumerateObject().Where(pair => pair.Name.StartsWith("0123456789")).ToArray();
            Assert.Equal(new[] { "first", "second" }, keys.Select(pair => pair.Value.GetString()!).Order());
        });
        Assert.Equal((512, "600"), (events[1].Name.Length, events[1][Prefix + "name.length"]));

        // Three fields of the first event and four of the second.
        var log = Assert.Single(job.Robot.Log, entry => entry.Message.Contains("truncated="));
        Assert.Contains("truncated=7)", log.Message);
        Assert.Equal(initialized, log.Message.Contains("Super run summary"));
        Assert.Equal(!initialized, log.Message.EndsWith("[SUPER-D031]"));
        Assert.Equal(TraceEventType.Information, log.EventType);
        Assert.Empty(job.Robot.Problems);
    }

    [Theory]
    [InlineData("gen_ai.input.messages")]
    [InlineData("gen_ai.output.messages")]
    [InlineData("gen_ai.system_instructions")]
    [InlineData("gen_ai.tool.definitions")]
    [InlineData("gen_ai.tool.call.arguments")]
    [InlineData("gen_ai.tool.call.result")]
    [InlineData("gen_ai.evaluation.explanation")]
    public void ContentOfGenerativeAiHasTheHigherLimitOfAzure(string key)
    {
        const int limit = 262_144;
        var whole = Text(limit - 4) + "last";
        var item = SendEvent("Asked", new() { [key] = whole }, 0);
        Assert.Equal(whole, item[key]);
        Assert.Null(item[key + ".length"]);

        // Azure Monitor compares the exact name.
        var other = key.ToUpperInvariant();
        item = SendEvent("Asked", new() { [key] = Text(300_000), [other] = Text(40_000) }, 2);
        Assert.Equal((limit, "300000"), (item[key]!.Length, item[key + ".length"]));
        Assert.EndsWith(Marker(300_000), item[key]);
        Assert.Equal((8192, "40000"), (item[other]!.Length, item[other + ".length"]));
    }

    [Theory]
    [InlineData(false, 40_000)]
    [InlineData(true, 8192)]
    public async Task APromptOfTrackEventArrivesWholeUnderItsStandardName(bool versioned, int arrives)
    {
        const string key = "gen_ai.input.messages";
        var job = new TransactionJob();
        job.Settings[SuperExtensionsSettingKeys.MaxValueLength] = 300_000;
        job.Settings[AppInsightsSettingKeys.UseVersionedDimensions] = versioned;
        var items = await job.Run(Workflow(new TrackEvent { EventName = "Asked", EventProperties = { [key] = new InArgument<string>(Text(40_000)) } }));

        var item = Assert.Single(items, item => item.Kind == "EventData");
        // Versioned events put the prefix for properties before the name.
        var name = versioned ? Names.PropertyPrefix + key : key;
        Assert.Equal(arrives, item[name]!.Length);
        Assert.Equal(versioned ? "40000" : null, item[name + ".length"]);
        Assert.Equal(versioned, Summary(job).Contains("truncated=1)"));
        Assert.Empty(job.Robot.Problems);
    }

    [Fact]
    public void LongKeysStayDistinctAndTheSameInEveryItem()
    {
        var shared = Text(150);
        string[] Keys(params string[] names)
        {
            var item = SendEvent("Placed", names.ToDictionary(name => name, name => Text(9000)), names.Length * 2);
            var all = item.Data.GetProperty("properties").EnumerateObject().Select(pair => pair.Name).ToArray();
            Assert.All(all, key => Assert.InRange(key.Length, 1, FieldLimits.Key));
            var keys = all.Where(key => !key.EndsWith(".length")).ToArray();
            Assert.All(keys, key => Assert.Equal("9000", item[key + ".length"]));
            return keys;
        }
        var first = Keys(shared + "a", shared + "b");
        Assert.Equal(2, first.Distinct().Count());
        // A fixed value, because saved queries contain it.
        Assert.Equal(Text(120) + "01...[9a7da900a3c169e7]", Assert.Single(Keys(shared + "a")));
        Assert.Contains(Text(120) + "01...[9a7da900a3c169e7]", first);
        Assert.Equal(150, Assert.Single(SendEvent("Placed", new() { [shared] = "x" }, 0)
            .Data.GetProperty("properties").EnumerateObject()).Name.Length);
    }

    [Theory]
    [InlineData(143, null)]
    [InlineData(144, "9aa7080cf05a4d4e")]
    [InlineData(150, "7e45a795c2c44678")]
    [InlineData(151, "182bab42a611ba61")]
    public void TheLengthIsFoundForEveryLengthOfAKey(int characters, string? hash)
    {
        var key = Text(160)[..characters];
        var shortForm = hash == null ? key : $"{Text(120)}01...[{hash}]";
        // Azure accepts a key of up to 150 characters, so it stays as it is. Its length has the suffix that queries look for.
        var sent = characters <= FieldLimits.Key ? key : shortForm;
        var item = SendEvent("Placed", new() { [key] = Text(9000) }, characters <= FieldLimits.Key ? 1 : 2);
        Assert.Equal(new[] { sent, shortForm + ".length" }.Order(), item.Data.GetProperty("properties").EnumerateObject().Select(pair => pair.Name).Order());
        Assert.InRange(shortForm.Length + ".length".Length, 1, FieldLimits.Key);
        Assert.Equal((8192, "9000"), (item[sent]!.Length, item[shortForm + ".length"]));
    }

    [Fact]
    public void TheLengthNeverReplacesADimensionOfTheUser()
    {
        var item = SendEvent(Text(600), new() { ["Body"] = Text(9000), ["Body.length"] = "mine", ["name"] = "Ada", ["name.length"] = "3" }, 2);
        Assert.Equal("mine", item["Body.length"]);
        Assert.EndsWith(Marker(9000), item["Body"]);
        Assert.Equal(("3", "600"), (item["name.length"], item[Prefix + "name.length"]));
    }

    [Theory]
    [InlineData("\ud83d\ude00", 1)]
    [InlineData("[hmac:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef]", 40)]
    [InlineData("[redacted]", 5)]
    [InlineData("[redacted:SecureString]", 12)]
    [InlineData("[redacted:Byte[]]", 15)]
    [InlineData("[redacted:Byte[]]", 16)]
    [InlineData("[redacted:Byte[][,]]", 16)]
    [InlineData("[redacted:Byte[][,]]", 19)]
    [InlineData("[unformattable:Order[]]", 22)]
    [InlineData("[redacted:Long]", 1000)]
    [InlineData("[unformattable:Long[]]", 1000)]
    public void ACutNeverSplitsACharacterOrAReplacement(string unit, int inside)
    {
        // The longest type name that .NET allows.
        unit = unit.Replace("Long", new string('N', 1023));
        int room = FieldLimits.Value - Marker(10_000).Length;
        var text = new string('x', room - inside) + unit;
        text += new string('x', 10_000 - text.Length);
        var item = SendEvent("Placed", new() { ["Body"] = text }, 1);
        Assert.Equal(new string('x', room - inside) + Marker(10_000), item["Body"]);
        // A replacement that ends right before the cut stays.
        text = new string('x', room - unit.Length) + unit;
        text += new string('x', 10_000 - text.Length);
        Assert.Equal(text[..room] + Marker(10_000), SendEvent("Placed", new() { ["Body"] = text }, 1)["Body"]);
    }

    [Fact]
    public void AValueThatIsCutTwiceKeepsOneMarkerWithTheFirstLength()
    {
        // The project's limit leaves a text whose marker does not fit into the limit of Azure.
        var cut = new ValueRedaction([], [], FieldLimits.Value - 5).Format(Text(20_000));
        Assert.True(cut.Length > FieldLimits.Value);
        var item = SendEvent("Placed", new() { ["Body"] = cut, ["Fake"] = "text...[truncated, 77 chars]" }, 1);
        Assert.InRange(item["Body"]!.Length, FieldLimits.Value - 5, FieldLimits.Value);
        Assert.EndsWith(Marker(20_000), item["Body"]);
        Assert.Equal(item["Body"]!.IndexOf("[truncated"), item["Body"]!.LastIndexOf("[truncated"));
        Assert.Equal("20000", item["Body.length"]);
        // Only a cut that Super made counts.
        Assert.Null(item["Fake.length"]);
    }

    private static RunContext Run(string process)
    {
        var robot = TestRobot.Create(".");
        ((TestRobot)robot).Publish(process);
        return new RunContext(Guid.NewGuid(), new RunMetadata { Job = JobInformation.Read(robot) }, ValueRedaction.Default);
    }

    [Fact]
    public void EveryColumnOfAJobIsShortenedWithItsLength()
    {
        var run = Run(Text(2000));
        var role = CloudRole.Of(run);
        var time = DateTime.UtcNow;
        var fault = new SpanFault(Text(1100), FaultKind.System, time, Message: Text(40_000));
        var step = new SpanRecord(run, "3333333333333333", run.Trace.SpanId, Text(1500), time, time)
        {
            Failed = true,
            Fault = fault,
            Attributes = [new(Names.ActivityState, Text(1200)), new(Names.Milestone, Text(9000)), new("gen_ai.tool.call.result", Text(9000))],
            Links = Enumerable.Range(1, 128).Select(i => new SpanLink(new TraceContext(new string('1', 32), i.ToString("x16"), 1))).ToArray(),
        };
        int shortened = 0;
        var items = Send(sender =>
        {
            foreach (var span in new[] { step, new SpanRecord(run, run.Trace.SpanId, null, Text(2000), time, time) { IsJob = true } })
            {
                sender.TrackSpan(SpanActivity.Convert(span, new AppInsightsSettings { CaptureExceptionMessages = true }, role, out int count), role);
                shortened += count;
            }
            shortened += sender.TrackEvent("Placed", new Dictionary<string, string>(), null, new(role, new(run.TraceId, run.Trace.SpanId, 1), run.ProcessName));
        });

        Assert.Equal(4, items.Length);
        int lengths = 0;
        Assert.All(items, item =>
        {
            Assert.Equal((256, "2000"), (item.Role.Item1!.Length, item[Prefix + "cloud_RoleName.length"]));
            Assert.EndsWith(Marker(2000), item.Role.Item1);
            lengths += item.Data.GetProperty("properties").EnumerateObject().Count(pair => pair.Name.EndsWith(".length"));
        });
        Assert.Equal(shortened, lengths);

        var request = Assert.Single(items, item => item.Kind == "RequestData");
        Assert.Equal((1024, "2000"), (request.Name.Length, request[Prefix + "name.length"]));
        var dependency = Assert.Single(items, item => item.Kind == "RemoteDependencyData");
        Assert.Equal((1024, "1500"), (dependency.Name.Length, dependency[Prefix + "name.length"]));
        // The operation of every item has the name of the request.
        Assert.Equal((request.Name, "2000"), (dependency.OperationName, dependency[Prefix + "operation_Name.length"]));
        Assert.Equal((request.Name, "2000"), (request.OperationName, request[Prefix + "operation_Name.length"]));
        Assert.Equal(request.Name, Assert.Single(items, item => item.Kind == "EventData").OperationName);
        var code = dependency.Data.GetProperty("resultCode").GetString()!;
        Assert.Equal((1024, "1200"), (code.Length, dependency[Prefix + "resultCode.length"]));
        Assert.Equal("9000", dependency[Names.Milestone + ".length"]);
        // On a span the name has a prefix, so the higher limit of the standard name does not apply.
        Assert.Equal((8192, "9000"), (dependency["super.property.gen_ai.tool.call.result"]!.Length, dependency["super.property.gen_ai.tool.call.result.length"]));
        Assert.Equal("128", dependency[Prefix + "links.length"]);
        Assert.Equal(100, dependency["_MS.links"]!.Split("operation_Id").Length - 1);

        var exception = Assert.Single(items, item => item.Kind == "ExceptionData");
        var details = exception.Data.GetProperty("exceptions")[0];
        var message = details.GetProperty("message").GetString()!;
        Assert.Equal((32_768, "40000"), (message.Length, exception[Prefix + "message.length"]));
        Assert.EndsWith(Marker(40_000), message);
        Assert.Equal((1024, "1100"), (details.GetProperty("typeName").GetString()!.Length, exception[Prefix + "type.length"]));
        Assert.Equal("9000", exception[Names.Milestone + ".length"]);
    }

    [Fact]
    public async Task ACustomSpanWithItsEventAndExceptionHasTheSameLimits()
    {
        const string content = "gen_ai.output.messages";
        string first = Text(150) + "a", second = Text(150) + "b";
        static InArgument Value(string text) => new InArgument<string>((ActivityContext _) => text);
        var error = new InvalidOperationException(Text(40_000));
        var span = new StartSpan
        {
            Name = Text(1500),
            Attributes = new() { ["note"] = Value(Text(10_000)), [first] = Value("first"), [second] = Value("second"), [content] = Value(Text(9000)) },
            Activities =
            {
                new AddSpanEvent { EventName = Text(600), Attributes = new() { ["note"] = Value(Text(10_000)), [content] = Value(Text(40_000)) } },
                new TryCatch
                {
                    Try = new Throw { DisplayName = "Call the service", Exception = new InArgument<Exception>(_ => error) },
                    Catches = { new Catch<Exception> { Action = new() { Handler = new RecordException { Exception = new InArgument<Exception>(_ => error) } } } },
                },
                new AddSpanAttributes { Target = SpanTarget.Root, Attributes = new() { ["note"] = Value(Text(10_000)) } },
            },
        };
        var job = new TransactionJob();
        job.Settings[SuperExtensionsSettingKeys.MaxValueLength] = 300_000;
        job.Settings[AppInsightsSettingKeys.CaptureExceptionMessages] = true;
        var items = await job.Run(Workflow(span));

        void IsShort(Received item, string key, int length) =>
            Assert.Equal((8192, Marker(length), length.ToString()), (item[key]!.Length, item[key]![^Marker(length).Length..], item[key + ".length"]));
        static string[] LongKeys(Received item) => item.Data.GetProperty("properties").EnumerateObject()
            .Where(pair => pair.Name.StartsWith("0123456789")).OrderBy(pair => pair.Value.GetString()).Select(pair => $"{pair.Name.Length} {pair.Value}").ToArray();

        IsShort(Assert.Single(items, item => item.Kind == "RequestData"), "note", 10_000);
        var dependency = Assert.Single(items, item => item.Kind == "RemoteDependencyData" && item.Name.StartsWith("0123456789"));
        Assert.Equal((1024, "1500"), (dependency.Name.Length, dependency[Prefix + "name.length"]));
        var exception = Assert.Single(items, item => item.Kind == "ExceptionData" && item.Parent == dependency.Id);
        Assert.All(new[] { dependency, exception }, item =>
        {
            IsShort(item, "note", 10_000);
            IsShort(item, "super.property." + content, 9000);
            Assert.Equal(new[] { "143 first", "143 second" }, LongKeys(item));
        });
        Assert.Equal(32_768, exception.Data.GetProperty("exceptions")[0].GetProperty("message").GetString()!.Length);
        Assert.Equal("40000", exception[Prefix + "message.length"]);

        var added = Assert.Single(items, item => item.Kind == "EventData");
        Assert.Equal((dependency.Id, 512, "600"), (added.Parent, added.Name.Length, added[Prefix + "name.length"]));
        IsShort(added, "note", 10_000);
        // An event keeps the standard name.
        Assert.Equal(Text(40_000), added[content]);

        // The request 1, the span 5, its event 2, the recorded exception 5 and the one of the step that raised it 1.
        Assert.Contains("truncated=14)", Summary(job));
        Assert.Empty(job.Robot.Problems);
    }

    [Fact]
    public void RecordsOfOtherPackagesPassTheSameLimits()
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink($"InstrumentationKey={Guid.NewGuid()}", null, null, receiver.Transport);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), sender);
        Assert.True(((IRunRecordSink)extension).TryEnqueueRecord(new SinkEvent("job.provenance", new Dictionary<string, string> { ["Record"] = Text(10_000) })));
        extension.Flush();
        var item = Received.Parse(receiver.Single("EventData").GetRawText());
        Assert.Equal((8192, "10000"), (item["Record"]!.Length, item["Record.length"]));
    }

    [Fact]
    public void ASinkOfTheCallerReceivesTheKeysAndNamesUnchanged()
    {
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings(), sink);
        client.TrackCustomEvent(Text(600), new Dictionary<string, object> { [Text(200)] = "x" });
        client.Flush();
        var item = Assert.Single(sink.Sent);
        Assert.Equal((600, Text(200)), (item.Name.Length, Assert.Single(item.Properties).Key));
    }
}
