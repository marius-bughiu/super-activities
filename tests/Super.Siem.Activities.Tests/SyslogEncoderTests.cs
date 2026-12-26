using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Super.Extensions;
using Xunit;
using static Super.Extensions.TelemetryConventions;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>The text of each message. The exact forms follow RFC 5424, the CEF standard version 25 and the LEEF 2.0 guide.</summary>
public sealed class SyslogEncoderTests
{
    private const string Id = "0f8fad5b-d9cb-469f-a165-70867728950e", Header = "<134>1 2026-03-19T10:15:30.125Z ROBOT01 super-activities 4711 http.request - ";
    private static readonly string Version = SuperAttacher.InformationalVersion(typeof(SyslogEncoder).Assembly).Split('+')[0];

    private static JsonObject Fields(string kind = "http.request", string outcome = "Closed") => new()
    {
        [Security + "time"] = "2026-03-19T10:15:30.1250000Z", [Security + "id"] = Id, [SecurityRecord.Name] = kind,
        [SecurityRecord.Outcome] = outcome, [HostName] = "ROBOT01", [SecurityRecord.UserName] = @"ACME\robot", [SecurityRecord.ExecutorPid] = 4711
    };

    private static SinkEvent Item(JsonObject record) =>
        new(SecurityRecord.Name, new Dictionary<string, string> { ["Record"] = record.ToJsonString() }, new DateTime(2026, 3, 19, 10, 15, 30, 125, DateTimeKind.Utc));

    private static string Encode(SyslogFormat format, JsonObject record, int max = 8192, int facility = 16) =>
        Encoding.UTF8.GetString(new SyslogEncoder(format, facility, max).Encode(Item(record))!);

    /// <summary>Read an extension as a receiver does: a key begins after a space and ends at a bare equals sign.</summary>
    private static Dictionary<string, string> Cef(string message)
    {
        string extension = message.Split('|', 8)[7];
        var keys = Regex.Matches(extension, @"(?:^| )([A-Za-z0-9]+)=");
        return keys.Select((key, i) => (Key: key.Groups[1].Value, Value: extension[(key.Index + key.Length)..(i + 1 < keys.Count ? keys[i + 1].Index : extension.Length)]))
            .ToDictionary(pair => pair.Key, pair => Regex.Replace(pair.Value, @"\\(.)", escape => escape.Groups[1].Value switch { "n" => "\n", "r" => "\r", var c => c }));
    }

    private static Dictionary<string, string> Leef(string message) =>
        message.Split('|', 7)[6].Split('\t').Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1]);

    [Fact]
    public void JsonIsTheUnchangedRecordAfterTheHeader()
    {
        var record = Fields();
        Assert.Equal(Header + record.ToJsonString(), Encode(SyslogFormat.Json, record));
    }

    [Fact]
    public void ACefMessageHasTheKeysOfTheDictionaryFirst()
    {
        var record = Fields();
        record[JobKey] = "11111111-2222-3333-4444-555555555555";
        record[ActivityDurationMs] = 12.5;
        record[TraceId] = "abc";
        Assert.Equal(Header + $"CEF:0|Super|Super Activities|{Version}|http.request|Http request|3|rt=1773915330125 externalId={Id} outcome=Closed " +
            @"dvchost=ROBOT01 dvcpid=4711 suser=ACME\\robot cfp1=12.5 cfp1Label=Duration in milliseconds cs1=11111111-2222-3333-4444-555555555555 cs1Label=Job key " +
            "SuperActivitiesEventTime=2026-03-19T10:15:30.1250000Z SuperActivitiesTraceId=abc", Encode(SyslogFormat.Cef, record));
    }

    [Fact]
    public void ALeefMessageDeclaresTheTabAndUsesTheKeysOfQRadar()
    {
        Assert.Equal(Header + $"LEEF:2.0|Super|Super Activities|{Version}|http.request|x09|devTime=1773915330125\tsev=3\tcat=Closed\tusrName=ACME\\robot\t" +
            $"resource=ROBOT01\tEventTime=2026-03-19T10:15:30.1250000Z\tEventId={Id}\tExecutorPid=4711", Encode(SyslogFormat.Leef, Fields()));
    }

    // The examples of the CEF standard, and what could end a value or a message too early.
    [Theory]
    [InlineData("blocked a |", "blocked a |")]
    [InlineData(@"blocked a \", @"blocked a \\")]
    [InlineData("blocked a =", @"blocked a \=")]
    [InlineData("Detected a threat.\n No action needed.", @"Detected a threat.\n No action needed.")]
    [InlineData("a\r\nb\rc", @"a\nb\rc")]
    [InlineData(@"\n", @"\\n")]
    [InlineData("a\tb\0c\u0085d\u2028e\u001bf", "a b c d e f")]
    [InlineData("Zürich 日本 😀", "Zürich 日本 😀")]
    public void CefEscapesWhatHasAMeaning(string value, string expected) => Assert.Equal(expected, SyslogEncoder.EscapeCef(value));

    [Fact]
    public void LeefReplacesTabsAndLineBreaksBecauseItHasNoEscapes() =>
        Assert.Equal("a b c|d=e\\f", SyslogEncoder.OneLine("a\tb\r\n\tc|d=e\\f"));

    [Theory]
    [InlineData("Json")]
    [InlineData("Cef")]
    [InlineData("Leef")]
    public void AHostileTextCanNeitherAddAMessageNorAKey(string format)
    {
        const string hostile = "x\n<8>1 - - - - - - fake\tsev=10 outcome=Success|\\";
        var record = Fields();
        record[ActivityDisplayName] = hostile;
        record[ServiceName] = hostile;
        record[PropertyPrefix + "Note"] = hostile;
        string message = Encode(Enum.Parse<SyslogFormat>(format), record);
        Assert.DoesNotContain(message, c => c is '\n' or '\r' || c == '\t' && format != "Leef");
        if (format == "Json") Assert.Equal(hostile, JsonDocument.Parse(message[Header.Length..]).RootElement.GetProperty(ServiceName).GetString());
        if (format == "Cef")
        {
            var pairs = Cef(message);
            Assert.Equal(("Closed", "x\n<8>1 - - - - - - fake sev=10 outcome=Success|\\"), (pairs["outcome"], pairs["cs2"]));
            Assert.DoesNotContain("sev", pairs.Keys);
        }
        if (format == "Leef")
        {
            var pairs = Leef(message);
            Assert.Equal(("3", "x <8>1 - - - - - - fake sev=10 outcome=Success|\\"), (pairs["sev"], pairs["ServiceName"]));
        }
    }

    [Theory]
    [InlineData("run.completed", "Closed", 6, 3)]
    [InlineData("run.completed", "Aborted", 3, 7)]
    [InlineData("run.completed", "Terminated", 3, 7)]
    [InlineData("run.faulted", "Faulted", 3, 7)]
    [InlineData("policy.gap", "Reported", 3, 7)]
    [InlineData("http.request", "Faulted", 4, 5)]
    [InlineData("ai.budget", "Reported", 4, 5)]
    [InlineData("test", "Reported", 6, 3)]
    public void TheSeverityFollowsTheEventAndItsOutcome(string kind, string outcome, int severity, int level)
    {
        Assert.StartsWith($"<{severity}>1 ", Encode(SyslogFormat.Json, Fields(kind, outcome), facility: 0));
        Assert.StartsWith($"<{23 * 8 + severity}>1 ", Encode(SyslogFormat.Json, Fields(kind, outcome), facility: 23));
        Assert.Equal(level.ToString(CultureInfo.InvariantCulture), Encode(SyslogFormat.Cef, Fields(kind, outcome)).Split('|')[6]);
        Assert.Equal(level.ToString(CultureInfo.InvariantCulture), Leef(Encode(SyslogFormat.Leef, Fields(kind, outcome)))["sev"]);
        // The error level is the one of the Windows event log.
        Assert.Equal(SecurityLogEntry.From(Item(Fields(kind, outcome))).IsError, severity == 3);
    }

    [Theory]
    [InlineData("BÜRO PC\n", "B_RO_PC_")]
    [InlineData(null, "-")]
    public void TheHeaderHasOnlyVisibleAscii(string? host, string expected)
    {
        var record = Fields();
        record[HostName] = host;
        if (host == null) record.Remove(HostName);
        record.Remove(SecurityRecord.ExecutorPid);
        Assert.StartsWith($"<134>1 2026-03-19T10:15:30.125Z {expected} super-activities - http.request - ", Encode(SyslogFormat.Json, record));
        record[HostName] = new string('h', 300);
        Assert.Equal(new string('h', 255), Encode(SyslogFormat.Json, record).Split(' ')[2]);
    }

    // Names of events stand in the header of every format without an escape.
    [Fact]
    public void EveryEventNameFitsTheHeader() => Assert.All(SecurityLogEntry.Ids.Keys, kind => Assert.Matches(@"\A[a-z._]{1,32}\z", kind));

    [Fact]
    public void AValueThatADictionaryDoesNotAllowKeepsItsOwnKey()
    {
        var record = Fields();
        record[SecurityRecord.OrchestratorPrefix + "action"] = new string('a', 64);
        record[SecurityRecord.OrchestratorPrefix + "client_ip"] = "2001:db8::1";
        record[ExceptionType] = "System.TimeoutException";
        record[SecurityRecord.Ai + "error_type"] = "timeout";
        var cef = Cef(Encode(SyslogFormat.Cef, record));
        Assert.DoesNotContain("act", cef.Keys);
        Assert.DoesNotContain("src", cef.Keys);
        Assert.Equal((64, "2001:db8::1", "System.TimeoutException", "timeout"), (cef["SuperActivitiesOrchestratorAction"].Length,
            cef["SuperActivitiesOrchestratorClientIp"], cef["reason"], cef["SuperActivitiesAiErrorType"]));
        Assert.Equal("2001:db8::1", Leef(Encode(SyslogFormat.Leef, record))["src"]);
        record[SecurityRecord.OrchestratorPrefix + "client_ip"] = "192.0.2.1";
        Assert.Equal("192.0.2.1", Cef(Encode(SyslogFormat.Cef, record))["src"]);
    }

    // CEF counts all spaces before a key except the last one as part of the value.
    [Fact]
    public void SpacesAndLineBreaksAtTheEdgesOfAValueStay()
    {
        var record = Fields();
        record[ServiceName] = " Invoices ";
        record[ActivityDisplayName] = "Step\n";
        string cef = Encode(SyslogFormat.Cef, record);
        Assert.Contains(@" cs2=Step\n cs2Label=Step", cef);
        Assert.Contains(" sourceServiceName= Invoices  ", cef);
        var leef = Leef(Encode(SyslogFormat.Leef, record));
        Assert.Equal((" Invoices ", "Step "), (leef["ServiceName"], leef["ActivityDisplayName"]));
    }

    // The examples of the record format have every kind of field.
    [Fact]
    public void EveryFieldOfTheExamplesArrivesOnce()
    {
        foreach (string file in Directory.GetFiles(Path.Combine(Root, "examples")).Where(file => Path.GetFileName(file) is not ("agent.json" or "chain.json")))
        {
            var record = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            var row = JsonNode.Parse(SentinelRow.Encode(Item(record)))!.AsObject();
            // The meaning of a custom key such as cs4 is no field of the record, but a field can end with Label too.
            // The two values that the header repeats have no key of their own.
            var cef = Cef(Encode(SyslogFormat.Cef, record, SyslogSettings.MaxBytes));
            Assert.Equal(row.Count - 1, cef.Keys.Count(key => !Regex.IsMatch(key, @"\A(?:cs|cn|cfp)[0-9]Label\z") && key != "rt"));
            Assert.Equal(row.Count - 1, Leef(Encode(SyslogFormat.Leef, record, SyslogSettings.MaxBytes)).Count - 2);
            Assert.EndsWith(" - " + record.ToJsonString(), Encode(SyslogFormat.Json, record, SyslogSettings.MaxBytes));
        }
    }

    [Theory]
    [InlineData("Json")]
    [InlineData("Cef")]
    [InlineData("Leef")]
    public void AMessageAboveTheLimitLosesWholeFieldsAndSaysHowMany(string format)
    {
        var encoder = Enum.Parse<SyslogFormat>(format);
        var record = Fields();
        for (int i = 0; i < 16; i++) record[PropertyPrefix + "P" + i] = new string("=\\ü"[i % 3], 256);
        string whole = Encode(encoder, record, SyslogSettings.MaxBytes);
        int size = Encoding.UTF8.GetByteCount(whole);
        Assert.DoesNotContain("mittedFields", whole);
        Assert.Equal(whole, Encode(encoder, record, size));

        string shorter = Encode(encoder, record, SyslogSettings.MinBytes);
        Assert.InRange(Encoding.UTF8.GetByteCount(shorter), SyslogSettings.MinBytes / 2, SyslogSettings.MinBytes);
        Assert.Contains(Id, shorter);
        Assert.Matches(format switch { "Json" => "omitted_fields\":[1-9]", "Cef" => "SuperActivitiesEventOmittedFields=[1-9]", _ => "\tEventOmittedFields=[1-9]" }, shorter);
        Assert.Null(new SyslogEncoder(encoder, 16, 100).Encode(Item(record)));
    }

    // The smallest limit has room for every record that this package can write.
    [Fact]
    public void EveryRecordFitsTheSmallestLimitWithoutItsLongTexts()
    {
        var record = new JsonObject();
        foreach (var column in SentinelRow.Columns.Where(column => !column.Field.EndsWith('*') && !column.Field.Contains(".audit.") && !column.Field.Contains(".agent.")))
            record[column.Field] = column.Type switch { "long" => 1234567, "real" => 1234.5, "boolean" => true, "datetime" => "2026-03-19T10:15:30.1250000Z", _ => new string('x', 512) };
        foreach (var (name, value) in Fields()) record[name] = value!.DeepClone();
        foreach (var format in Enum.GetValues<SyslogFormat>())
            Assert.InRange(Encoding.UTF8.GetByteCount(Encode(format, record, SyslogSettings.MinBytes)), 1, SyslogSettings.MinBytes);
    }
}
