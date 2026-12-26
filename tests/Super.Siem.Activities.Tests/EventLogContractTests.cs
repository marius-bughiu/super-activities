using System.Diagnostics.Tracing;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Super.Extensions;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

public sealed class EventLogContractTests
{
    // Rules in a SIEM select events by these values and read the fields by name or position. Add lines for
    // new events. A line that was released never changes.
    private static readonly (int Id, string Kind, string EtwName, EventLevel Level)[] Published =
    [
        (100, "run.started", "RunStarted", EventLevel.Informational),
        (101, "run.completed", "RunCompleted", EventLevel.Informational),
        (102, "run.faulted", "RunFaulted", EventLevel.Error),
        (103, "run.completed", "RunAborted", EventLevel.Error),
        (110, "credential.read", "CredentialRead", EventLevel.Informational),
        (111, "asset.read", "AssetRead", EventLevel.Informational),
        (112, "secret.read", "SecretRead", EventLevel.Informational),
        (120, "http.request", "HttpRequest", EventLevel.Informational),
        (121, "mail.send", "MailSend", EventLevel.Informational),
        (130, "file.write", "FileWrite", EventLevel.Informational),
        (131, "file.move", "FileMove", EventLevel.Informational),
        (132, "file.delete", "FileDelete", EventLevel.Informational),
        (140, "process.start", "ProcessStart", EventLevel.Informational),
        (141, "code.invoke", "CodeInvoke", EventLevel.Informational),
        (142, "powershell.invoke", "PowershellInvoke", EventLevel.Informational),
        (143, "python.invoke", "PythonInvoke", EventLevel.Informational),
        (150, "database.execute", "DatabaseExecute", EventLevel.Informational),
        (160, "ui.target", "UiTarget", EventLevel.Informational),
        (170, "ai.invoke", "AiInvoke", EventLevel.Informational),
        (171, "mcp.invoke", "McpInvoke", EventLevel.Informational),
        (172, "ai.call", "AiCall", EventLevel.Informational),
        (190, "ai.budget", "AiBudget", EventLevel.Informational),
        (191, "ai.usage", "AiUsage", EventLevel.Informational),
        (200, "business", "Business", EventLevel.Informational),
        (201, "test", "Test", EventLevel.Informational),
        (202, "policy.rejected", "PolicyRejected", EventLevel.Error),
        (203, "policy.unavailable", "PolicyUnavailable", EventLevel.Error),
        (204, "policy.gap", "PolicyGap", EventLevel.Error),
        (210, "orchestrator.audit", "OrchestratorAudit", EventLevel.Informational),
        (211, "orchestrator.organization_audit", "OrchestratorOrganizationAudit", EventLevel.Informational),
        (212, "job.created", "JobCreated", EventLevel.Informational),
        (213, "job.started", "JobStarted", EventLevel.Informational),
        (214, "job.completed", "JobCompleted", EventLevel.Informational),
        (215, "job.faulted", "JobFaulted", EventLevel.Informational),
        (216, "job.stopped", "JobStopped", EventLevel.Informational)
    ];
    private static readonly string[] Payload = ["Message", "Record"];
    private const string Provider = "M.Super.Siem", ProviderId = "e9dfd9e1-0201-51a7-3227-12c37afbd6eb", Log = "SuperActivities";
    private static readonly string LogGuide = File.ReadAllText(Path.Combine(Root, "event-log.md")).ReplaceLineEndings("\n");

    private static JsonObject Example(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "examples", name + ".json")))!.AsObject();

    private static SinkEvent Item(JsonObject record) => new("Super.Security", new Dictionary<string, string> { ["Record"] = record.ToJsonString() });

    internal static IEnumerable<int> Ids => Published.Select(line => line.Id);

    // Two lines of the table are the end of a run. Only the outcome tells them apart.
    private static string Outcome(int id) => id == 103 ? "Aborted" : "Closed";

    private static JsonObject Example(string kind, string outcome)
    {
        var record = Example("activity");
        record[SecurityRecord.Name] = kind;
        record[SecurityRecord.Outcome] = outcome;
        return record;
    }

    [Fact]
    public void EveryEventOfTheRecordFormatHasItsPublishedId()
    {
        Assert.Equal((Log, Provider), (SecurityEventLogSink.Log, SecurityEventLogSink.Source));
        var names = JsonNode.Parse(Schema)!["properties"]![SecurityRecord.Name]!["examples"]!.AsArray().Select(name => name!.GetValue<string>());
        // The CLI writes the commands of coding agents to its own files. The audit trail writes the others to its own
        // chain. Neither uses this log.
        string[] elsewhere = ["agent.command", "activity.fault", "job.provenance", "audit.started", "audit.gap", "audit.checkpoint", "evidence.sealed", "evidence.attached"];
        Assert.Equal(names.Except(elsewhere).Order(), Published.Select(line => line.Kind).Distinct().Order());
        Assert.Distinct(Ids);
        Assert.Equal(Published.Where(line => line.Id != 103).Select(line => (line.Id, line.Kind)),
            SecurityLogEntry.Ids.Select(pair => (pair.Value, pair.Key)).Order());
        Assert.All(Published, line =>
        {
            var entry = SecurityLogEntry.From(Item(Example(line.Kind, Outcome(line.Id))));
            Assert.Equal((line.Id, line.Level == EventLevel.Error), (entry.Id, entry.IsError));
            Assert.StartsWith($"{line.Kind}: {Outcome(line.Id)}\r\n", entry.Message);
        });
    }

    // Windows can filter by ID and level but not by a value in a text. The record format counts these runs as failed.
    [Fact]
    public void ARunThatWasAbortedOrTerminatedHasAnErrorOfItsOwn()
    {
        var ends = Enum.GetValues<RunOutcome>().ToDictionary(outcome => outcome, outcome => SecurityLogEntry.From(Item(
            Example(outcome == RunOutcome.Faulted ? "run.faulted" : "run.completed", outcome.ToString()))));
        Assert.Equal(new Dictionary<RunOutcome, (int, bool)>
        {
            [RunOutcome.Closed] = (101, false), [RunOutcome.Canceled] = (101, false), [RunOutcome.Faulted] = (102, true),
            [RunOutcome.Aborted] = (103, true), [RunOutcome.Terminated] = (103, true)
        }, ends.ToDictionary(end => end.Key, end => (end.Value.Id, end.Value.IsError)));
        Assert.All(ends, end => Assert.Matches($@"(?m)^\| {end.Value.Id} \| .*`{end.Key}`", LogGuide));
        // A single action keeps its ID and level whatever its outcome is.
        Assert.All(new[] { "Closed", "Faulted", "Canceled", "Aborted" }, outcome =>
        {
            var entry = SecurityLogEntry.From(Item(Example("credential.read", outcome)));
            Assert.Equal((110, false), (entry.Id, entry.IsError));
        });
    }

    // The manifest is what the runtime gives to an ETW session.
    [Fact]
    public void EtwPublishesTheSameEventsWithNamedFields()
    {
        XNamespace ns = "http://schemas.microsoft.com/win/2004/08/events";
        var provider = XDocument.Parse(EventSource.GenerateManifest(typeof(SecurityTrace), null)!).Descendants(ns + "provider").Single();
        Assert.Equal((Provider, new Guid(ProviderId)), ((string)provider.Attribute("name")!, (Guid)provider.Attribute("guid")!));
        var templates = provider.Descendants(ns + "template").ToDictionary(template => (string)template.Attribute("tid")!,
            template => template.Elements(ns + "data").Select(field => $"{field.Attribute("name")!.Value} {field.Attribute("inType")!.Value}"));
        // The runtime reserves the values around this range for its own messages.
        var events = provider.Descendants(ns + "event").Where(item => (int)item.Attribute("value")! is > 0 and < 65000).ToArray();
        Assert.Equal(Published.Select(line => (line.Id, line.EtwName, "win:" + line.Level, 0)), events.Select(item =>
            ((int)item.Attribute("value")!, (string)item.Attribute("symbol")!, (string)item.Attribute("level")!, (int?)item.Attribute("version") ?? 0))
            .Order());
        Assert.All(events, item => Assert.Equal(Payload.Select(name => name + " win:UnicodeString"), templates[(string)item.Attribute("template")!]));
    }

    [Fact]
    public void AnEtwSessionReceivesEachEventWithTheMessageAndTheRecord()
    {
        using var trace = new TraceSession();
        foreach (var line in Published)
        {
            var record = Example(line.Kind, Outcome(line.Id));
            SecurityTrace.Log.Write(Item(record));
            var item = trace.Events[^1];
            Assert.Equal((line.Id, line.EtwName, line.Level), (item.EventId, item.EventName, item.Level));
            Assert.Equal(Payload, item.PayloadNames!);
            Assert.StartsWith($"{line.Kind}: {Outcome(line.Id)}\r\n", (string)item.Payload![0]!);
            Assert.Equal(record.ToJsonString(), item.Payload[1]);
        }
        Assert.Equal(Published.Length, trace.Events.Length);
        Assert.Null(SecurityTrace.Log.ConstructionException);
    }

    [Fact]
    public void TheGuidePublishesTheTableAndTheProvider()
    {
        var rows = Regex.Matches(LogGuide, @"^\| (\d+) \| `([a-z._]+)` \| (\w+) \|", RegexOptions.Multiline)
            .Select(row => (int.Parse(row.Groups[1].Value), row.Groups[2].Value, row.Groups[3].Value));
        Assert.Equal(Published.Select(line => (line.Id, line.Kind, line.Level == EventLevel.Error ? "Error" : "Information")), rows);
        Assert.All(new[] { Log, Provider, ProviderId }, name => Assert.Contains($"`{name}`", LogGuide));
    }

    // EventLogTests runs the script on Windows. This finds a mismatch on every system.
    [Fact]
    public void TheScriptRegistersTheSameLogAndTheGuideListsItsOptions()
    {
        string script = File.ReadAllText(Path.Combine(Root, "Register-SuperEventLog.ps1")).ReplaceLineEndings("\n");
        Assert.Contains($"\n$log = '{Log}'\n$source = '{Provider}'\n", script);
        Assert.StartsWith("#Requires -Version 5.1\n#Requires -RunAsAdministrator\n", script);
        // Windows PowerShell reads a script without a byte order mark in the code page of the machine.
        Assert.DoesNotMatch(@"[^\x00-\x7F]", script);

        var options = Regex.Matches(script, @"^    \[(int|string|switch)\] \$(\w+)(?: = '?(\w+)'?)?,?$", RegexOptions.Multiline)
            .Select(option => (Name: option.Groups[2].Value, Default: option.Groups[3].Value)).ToArray();
        Assert.Equal(["MaximumSizeMB", "WhenFull", "Uninstall", "Force"], options.Select(option => option.Name));
        Assert.All(options, option => Assert.Contains(option.Default.Length > 0 ? $"| `-{option.Name}` | `{option.Default}` |" : $"`-{option.Name}`", LogGuide));
    }

    [Fact]
    public void TheMessageSaysWhoDidWhatInWhichProcess()
    {
        Assert.Equal("""
            run.started: Started
            Process: ExampleInvoiceExport
            Version: 1.2.0
            Job: 4a2f8123-aeba-48e1-bea7-9207d521a226
            Folder: Training
            Robot: demo-robot
            User: robot-user
            Machine: ROBOT-01
            Executor PID: 4120
            Executor created: 2026-03-19T10:15:02.3512876Z
            """.ReplaceLineEndings("\r\n"), SecurityLogEntry.From(Item(Example("run"))).Message);

        var step = Example("activity");
        step[Security + "outcome"] = "Faulted";
        step[TelemetryConventions.ExceptionType] = "System.TimeoutException";
        string message = SecurityLogEntry.From(Item(step)).Message;
        Assert.StartsWith("""
            credential.read: Faulted
            Process: ExampleInvoiceExport
            Version: 1.2.0
            Job: 4a2f8123-aeba-48e1-bea7-9207d521a226
            Step: Get portal sign-in
            Activity: UiPath.Core.Activities.GetRobotCredential
            Exception: System.TimeoutException
            Folder: Training

            """.ReplaceLineEndings("\r\n"), message);
        // Inputs need the operator's consent for the record. They stay out of the text for people.
        Assert.DoesNotContain("InvoicePortal", message);
    }

    // A person chooses names of steps and folders. Event Viewer replaces %1 and similar codes in every text.
    [Theory]
    [InlineData("Export\r\nExecutor PID: 1")]
    [InlineData("Export\nJob: 0")]
    [InlineData("Export\u2028Job: 0\u2029\u0085\u0000\t")]
    [InlineData("100%1")]
    [InlineData("%%1 and %%%2")]
    [InlineData("fe80::1ff:fe23:4567:890a%12")]
    [InlineData("50% of all")]
    public void ANameCanNeitherForgeALineNorHideAText(string name)
    {
        var record = Example("activity");
        int lines = SecurityLogEntry.From(Item(record)).Message.Split("\r\n").Length;
        record[TelemetryConventions.ActivityDisplayName] = name;
        var entry = SecurityLogEntry.From(Item(record));

        Assert.Equal(lines, entry.Message.Split("\r\n").Length);
        Assert.DoesNotMatch(@"%[%0-9]|[^\P{C}\r\n]|[\u2028\u2029]", entry.Message);
        Assert.Contains("\r\nExecutor PID: 4120\r\n", entry.Message);
        Assert.DoesNotContain('%', entry.Record);
        Assert.Equal(name, JsonSerializer.Deserialize<JsonElement>(entry.Record).Step());
    }

    [Fact]
    public void AShortRecordStaysUntouched()
    {
        string json = Example("activity").ToJsonString();
        Assert.Same(json, SecurityLogEntry.Fit(json, json.Length));
        Assert.Equal(json, SecurityLogEntry.From(Item(Example("activity"))).Record);
    }

    [Fact]
    public void ALongRecordLosesInputsAndPropertiesFirstAndSaysHowMany()
    {
        var record = Example("activity");
        record[TelemetryConventions.ArgumentPrefix + "FolderPath"] = new string('b', 256);
        string complete = record.ToJsonString();
        // The longest input is enough here, so the asset name stays.
        var copy = JsonNode.Parse(SecurityLogEntry.Fit(complete, complete.Length - 1))!.AsObject();
        Assert.True(record.Remove(TelemetryConventions.ArgumentPrefix + "FolderPath"));
        record[SecurityRecord.OmittedFields] = 1;
        Assert.Equal(record.ToJsonString(), copy.ToJsonString());
        Assert.Empty(Super.Json.Activities.JsonSchemaValidator.Validate(copy.ToJsonString(), Schema));
        Assert.EndsWith("\r\nFields left out: 1", SecurityLogEntry.From(Item(copy)).Message);
    }

    /// <summary>A record with a new ID. With 512 as the length of its texts it is the largest one that a forwarder can build.</summary>
    internal static string Largest(string example, int texts, char id = 'é')
    {
        var record = Example(example);
        record[SecurityRecord.Prefix + "id"] = Guid.NewGuid().ToString("D");
        if (texts == 0) return record.ToJsonString();
        record[SecurityRecord.Label] = new string('L', 64);
        // Each of these characters becomes six in JSON.
        foreach (var field in JsonNode.Parse(Schema)!["properties"]!.AsObject().Where(field => (string?)field.Value!["$ref"] == "#/$defs/text" &&
            !field.Key.Contains(".audit."))) record[field.Key] = new string(field.Key.EndsWith(".id") ? id : 'é', texts);
        foreach (var prefix in new[] { TelemetryConventions.ArgumentPrefix, TelemetryConventions.PropertyPrefix })
            for (char first = 'A'; first < 'Q'; first++) record[prefix + first + new string('n', 63)] = new string('%', texts / 2);
        return record.ToJsonString();
    }

    [Theory]
    [InlineData(2300)]
    [InlineData(4095)]
    public void AShortenedRecordOfAChainKeepsItsPlaceInTheChain(int limit)
    {
        var record = JsonNode.Parse(Largest("chain", texts: 256))!.AsObject();
        var copy = JsonNode.Parse(SecurityLogEntry.Fit(record.ToJsonString(), limit))!.AsObject();
        Assert.True(copy.ContainsKey(SecurityRecord.OmittedFields));
        foreach (var name in new[] { "id", "sequence", "previous_sha256", "checkpoint" })
            Assert.Equal(record[TelemetrySchema.Prefix + "audit.chain." + name]!.ToJsonString(), copy[TelemetrySchema.Prefix + "audit.chain." + name]?.ToJsonString());
    }

    [Theory]
    [InlineData(4095, '1')]
    [InlineData(4095, 'é')]
    [InlineData(SecurityLogEntry.MaxRecord, '1')]
    public void EvenTheLargestRecordKeepsItsIdsTimesAndNumbers(int limit, char id)
    {
        string complete = Largest("activity", texts: 512, id);
        var record = JsonNode.Parse(complete)!.AsObject();
        string shortened = SecurityLogEntry.Fit(complete.Replace("%", "\\u0025"), limit);
        Assert.InRange(shortened.Length, 1, limit);
        Assert.Empty(Super.Json.Activities.JsonSchemaValidator.Validate(shortened, Schema));
        var copy = JsonNode.Parse(shortened)!.AsObject();
        Assert.Equal(record.Count - copy.Count + 1, copy[SecurityRecord.OmittedFields]!.GetValue<int>());
        string[] kept = [SecurityRecord.Prefix + "id", SecurityRecord.Prefix + "time", TelemetryConventions.WorkflowInstanceId,
            TelemetryConventions.TraceId, TelemetryConventions.JobKey, TelemetryConventions.ActivityDurationMs,
            SecurityRecord.ExecutorPid, SecurityRecord.ExecutorCreated, SecurityRecord.ExecutorFileTime];
        // The runtime builds the ID of an activity from digits and dots. Only another text can be too long to stay.
        if (id == '1') kept = [.. kept, TelemetryConventions.ActivityId, TelemetryConventions.ActivityInstanceId, TelemetryConventions.OrganizationId];
        Assert.All(kept, name => Assert.Equal(record[name]!.ToJsonString(), copy[name]?.ToJsonString()));
        // Each text that is still there is complete.
        Assert.All(copy.Where(field => field.Key != SecurityRecord.OmittedFields), field =>
            Assert.Equal(record[field.Key]!.ToJsonString(), field.Value!.ToJsonString()));

        // Windows accepts 31,839 characters in one text of the event log and 64 KB of UTF-16 text in an ETW event.
        var entry = SecurityLogEntry.From(Item(record));
        Assert.InRange(entry.Message.Length, 1, 31_839);
        Assert.InRange(entry.Record.Length, 1, 31_839);
        Assert.InRange(2 * (entry.Message.Length + entry.Record.Length), 1, 60_000);
    }
}
