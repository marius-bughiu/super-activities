using System.Diagnostics.Tracing;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Xml.XPath;
using Super.Extensions;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>Check the collector samples without their collectors. EventLogTests also runs the filters against a real log.</summary>
public sealed class EventLogSampleTests
{
    private const string Log = SecurityEventLogSink.Log, Source = SecurityEventLogSink.Source;
    private static readonly JsonObject Rule = JsonNode.Parse(Sample("data-collection-rule.json"))!["properties"]!.AsObject();
    private static readonly string Query = Sample("job-processes.kql");

    private static string Sample(string name) => File.ReadAllText(Path.Combine(Root, "event-log", name)).ReplaceLineEndings("\n");

    private static (string Log, string XPath) Split(string query) => (query.Split('!', 2)[0], query.Split('!', 2)[1]);

    internal static (string Log, string XPath)[] AzureQueries =>
        [.. Rule["dataSources"]!["windowsEventLogs"]![0]!["xPathQueries"]!.AsArray().Select(query => Split(query!.GetValue<string>()))];

    internal static (string Log, string XPath) RunsOnly =>
        Split(Regex.Match(Sample("README.md"), "^```text\n(.+)\n```$", RegexOptions.Multiline).Groups[1].Value);

    internal static string ForwardingQuery => Forwarding("Query")!.Trim();

    internal static string RecordPattern => Regex.Match(Query, "@'(.+)', 1, EventData").Groups[1].Value;

    private static string? Forwarding(string name) =>
        (string?)XDocument.Parse(Sample("subscription.xml")).Root!.Element(Schema + name);

    private static readonly XNamespace Schema = "http://schemas.microsoft.com/2006/03/windows/events/subscription";

    // Windows evaluates a filter against the XML of an event. Its dialect is a subset of XPath 1.0.
    private static int[] Selected(string xpath)
    {
        var events = EventLogContractTests.Ids.Prepend(1).Select(id => (Id: id, Provider: Source)).Append((Id: 100, Provider: "Other"));
        return [.. events.Where(item => new XDocument(new XElement("Event", new XElement("System",
                new XElement("Provider", new XAttribute("Name", item.Provider)), new XElement("EventID", item.Id)))).XPathSelectElements(xpath).Any())
            .Select(item => item.Id)];
    }

    [Fact]
    public void TheAzureRuleSendsTheWholeLogToOneWorkspace()
    {
        var query = Assert.Single(AzureQueries);
        Assert.Equal(Log, query.Log);
        Assert.Equal([1, .. EventLogContractTests.Ids], Selected(query.XPath));
        Assert.Equal((Log, "100,101,102,103"), (RunsOnly.Log, string.Join(',', Selected(RunsOnly.XPath))));
        // The guide repeats the filter for the local test without the log name.
        Assert.Contains($"-LogName {Log} -FilterXPath \"{RunsOnly.XPath}\"", Sample("README.md"));

        var source = Assert.Single(Rule["dataSources"]!["windowsEventLogs"]!.AsArray())!;
        var workspace = Assert.Single(Rule["destinations"]!["logAnalytics"]!.AsArray())!;
        var flow = Assert.Single(Rule["dataFlows"]!.AsArray())!;
        Assert.Equal("""["Microsoft-Event"]""", source["streams"]!.ToJsonString());
        Assert.Equal(source["streams"]!.ToJsonString(), flow["streams"]!.ToJsonString());
        Assert.Equal((string?)workspace["name"], (string?)Assert.Single(flow["destinations"]!.AsArray()));
        Assert.Contains("/subscriptions/00000000-0000-0000-0000-000000000000/", (string?)workspace["workspaceResourceId"]);
    }

    [Fact]
    public void TheForwarderStanzaNamesTheLogAndKeepsBothTexts()
    {
        var lines = Sample("inputs.conf").Split('\n').Where(line => line.Length > 0 && line[0] != '#').ToArray();
        Assert.Equal($"[WinEventLog://{Log}]", lines[0]);
        var settings = lines[1..].Select(line => line.Split(" = ")).ToDictionary(pair => pair[0], pair => pair[1]);
        Assert.Equal(new Dictionary<string, string>
        {
            ["disabled"] = "0", ["start_from"] = "oldest", ["current_only"] = "0", ["renderXml"] = "true", ["index"] = "example"
        }, settings);
    }

    [Fact]
    public void TheSubscriptionForwardsTheWholeLogWithItsMessages()
    {
        var select = Assert.Single(XDocument.Parse(ForwardingQuery).Root!.Elements("Query"), query => (string?)query.Attribute("Path") == Log)
            .Elements("Select").Single();
        Assert.Equal(Log, (string?)select.Attribute("Path"));
        Assert.Equal([1, .. EventLogContractTests.Ids], Selected(select.Value));
        Assert.Equal(("SourceInitiated", "RenderedText", "ForwardedEvents", "http://schemas.microsoft.com/wbem/wsman/1/windows/EventLog"),
            (Forwarding("SubscriptionType"), Forwarding("ContentFormat"), Forwarding("LogFile"), Forwarding("Uri")));
        // The sample of the vendor contains a date in the past.
        Assert.Null(Forwarding("Expires"));
        Assert.Contains($"wecutil gr {Forwarding("SubscriptionId")}", Sample("README.md"));
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("&quot;")]
    public void TheHuntingQueryFindsTheRecordInTheEventData(string quotationMark)
    {
        var record = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "examples", "activity.json")))!.AsObject();
        // A name with the start of a record must not hide the real one.
        record[TelemetryConventions.ActivityDisplayName] = """{"io.github.marius_bughiu.super.security.time":"0"}""";
        var entry = SecurityLogEntry.From(new SinkEvent("Synthetic", new Dictionary<string, string> { ["Record"] = record.ToJsonString() }));
        string data = "<EventData>" + string.Concat(new[] { entry.Message, entry.Record }.Select(text =>
            $"<Data>{text.Replace("\"", quotationMark)}</Data>")) + "</EventData>";
        Assert.Equal(entry.Record, Regex.Match(data, RecordPattern).Groups[1].Value.Replace("&quot;", "\""));
        Assert.Contains("1, EventData), '&quot;', '\"')", Query);
    }

    // The columns that the query may use, from the reference pages of the two tables:
    // https://learn.microsoft.com/en-us/azure/azure-monitor/reference/tables/event
    // https://learn.microsoft.com/en-us/defender-xdr/advanced-hunting-deviceprocessevents-table
    private static readonly string[] Columns = ["Event", "EventLog", "Source", "EventID", "EventData", "Computer",
        "DeviceProcessEvents", "DeviceName", "AccountName", "FileName", "ProcessId", "ProcessCommandLine", "ProcessCreationTime",
        "InitiatingProcessId", "InitiatingProcessCreationTime"];
    private static readonly string[] Language = ["let", "where", "and", "between", "extend", "parse_json", "replace_string", "extract", "tostring",
        "todatetime", "tolong", "summarize", "minif", "maxif", "by", "substring", "tolower", "split", "join", "kind", "inner", "on", "left", "right",
        "abs", "1ms", "coalesce", "isnotnull", "now", "project", "order", "asc"];

    // The parser for this language has a license that this repository does not accept, so check the names and the brackets.
    [Fact]
    public void TheHuntingQueryUsesOnlyKnownColumnsAndFields()
    {
        const string text = @"@?'[^']*'|""[^""]*""";
        string code = Regex.Replace(Query, "^ *//.*$", "", RegexOptions.Multiline);
        string[] texts = [.. Regex.Matches(code, text).Select(match => match.Value)];
        code = Regex.Replace(code, text, " ");
        var names = Regex.Matches(code, @"\b(?!\d+\b)\w+").Select(match => match.Value).ToHashSet();
        var own = Regex.Matches(code, @"(\w+) = ").Select(match => match.Groups[1].Value).ToHashSet();
        Assert.Empty(names.Except(own).Except(Language).Except(Columns));
        Assert.Empty(Columns.Except(names));

        var fields = JsonNode.Parse(SecurityTestData.Schema)!["properties"]!.AsObject();
        Assert.Equal(4, texts.Count(name => name.StartsWith("\"io.") && fields.ContainsKey(name.Trim('"'))));
        Assert.Equal(4, texts.Count(name => name.StartsWith("\"io.")));
        Assert.Contains($"EventLog == \"{Log}\" and Source == \"{Source}\" and EventID between (100 .. 103)", Query);
        Assert.Equal(code.Count(c => c == '('), code.Count(c => c == ')'));
        Assert.Equal(code.Count(c => c == '['), code.Count(c => c == ']'));
        // Join on the process that started the program. A process ID alone can belong to a later process.
        Assert.Contains("$left.InitiatingProcessId == $right.ExecutorId", code);
        Assert.Contains("abs(InitiatingProcessCreationTime - ExecutorCreated) < 1ms", code);
        // Without both events the range is open and can contain the programs of other jobs. Each row must say so.
        Assert.Contains("ProcessCreationTime between (coalesce(Started, ExecutorCreated) .. coalesce(Ended, now()))", code);
        Assert.Contains("StartAndEndKnown = isnotnull(Started) and isnotnull(Ended)", code);
        Assert.Contains("`StartAndEndKnown`", Sample("README.md"));
    }
}
