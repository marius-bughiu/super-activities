using System.Activities;
using System.Activities.Presentation.ViewState;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Super.Audit.Activities;
using Super.Extensions;
using Xunit;
using static Super.Extensions.TelemetryConventions;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>AI records in the destinations of the forwarder. Every record is checked against the schema when it is read.</summary>
public sealed class AiRecordTests : IDisposable
{
    private const string Prompt = "Summarize the complaint of Dana Example, order 7731.";
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    private static Activity? _sample;
    private readonly RobotJob _job = new();

    public void Dispose() => _job.Dispose();

    private static Activity Sample()
    {
        if (_sample != null) return _sample;
        string path = Path.Combine(AppContext.BaseDirectory, "siem", "ai-audit", "Main.xaml");
        var settings = new ActivityXamlServicesSettings { CompileExpressions = true };
        try { return _sample = ActivityXamlServices.Load(path, settings); }
        // The Visual Basic compiler occasionally fails on ARM64 before any workflow runs.
        catch (NullReferenceException error) when (error.Source == "Microsoft.CodeAnalysis") { return _sample = ActivityXamlServices.Load(path, settings); }
    }

    private void UseKey()
    {
        _job.ProjectSettings[SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"cases-2026","mode":"hmac"}""";
        _job.ProjectSettings[SuperExtensionsSettingKeys.RedactionHmacKey] = "asset:JoinKey";
        _job.Assets["JoinKey"] = Convert.ToBase64String(Key);
    }

    private static string Hash(string text) =>
        $"[hmac:{Convert.ToHexString(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(text))).ToLowerInvariant()}]";

    private static string? Ai(JsonElement record, string name) =>
        record.TryGetProperty(SecurityRecord.Ai + name, out var value) ? value.ToString() : null;

    [Theory]
    [InlineData("completed", "completed", null)]
    [InlineData("failed", "failed", typeof(TimeoutException))]
    // An error status and an activity with Continue on error raise no exception.
    [InlineData("rejected", "failed", typeof(InvalidOperationException))]
    [InlineData("hidden", "failed", typeof(InvalidOperationException))]
    [InlineData("blocked", "blocked", null)]
    public void EachCallOfTheSampleHasOneRecordInTheFile(string simulate, string result, Type? failure)
    {
        UseKey();
        var error = _job.Invoke(Sample(), new() { ["in_Prompt"] = Prompt, ["in_Simulate"] = simulate });
        Assert.Equal(failure, error?.GetType());

        var record = Assert.Single(_job.Records);
        Assert.Equal(("ai.call", result), (record.Kind(), Ai(record, "outcome")));
        Assert.Equal((_job.Id.ToString("D"), "Sample process", Environment.UserName),
            (record.Text(JobKey), record.Text(ServiceName), record.Text(SecurityRecord.UserName)));
        Assert.Contains("Main > Is the prompt allowed? > ", record.Text(SecurityRecord.ActivityPath));
        Assert.EndsWith($" > Private: Record the {result} call", record.Text(SecurityRecord.ActivityPath));
        Assert.Equal(typeof(WriteAiAuditRecord).FullName, record.Text(ActivityClrType));
        Assert.Equal((Hash(Prompt), "keyed", "cases-2026"), (Ai(record, "input_hash"), Ai(record, "hash_state"), Ai(record, "redaction_id")));
        Assert.Equal(result == "completed" ? Hash("The customer asks for a refund.") : null, Ai(record, "output_hash"));
        Assert.DoesNotContain("Dana", record.GetRawText());
        Assert.DoesNotContain("refund", record.GetRawText());
        Assert.DoesNotContain("did not answer", record.GetRawText());

        Assert.Equal(failure?.FullName, Ai(record, "error_type"));
        Assert.Equal(result == "blocked" ? "block" : null, Ai(record, "verdict"));
        bool completed = result == "completed";
        Assert.Equal(completed ? 412 : null, record.TryGetProperty("gen_ai.usage.input_tokens"u8, out var tokens) ? tokens.GetInt64() : (long?)null);
        Assert.Equal((completed ? "approved" : null, completed ? "reviewer-01" : null, completed), (Ai(record, "decision"), Ai(record, "approver"), Ai(record, "decision_time") != null));
    }

    [Fact]
    public void WithoutAKeyTheFileHasNeitherTextNorHash()
    {
        Assert.Null(_job.Invoke(Sample(), new() { ["in_Prompt"] = Prompt, ["in_Simulate"] = "completed" }));
        var record = Assert.Single(_job.Records);
        Assert.Equal(("no_key", null, null), (Ai(record, "hash_state"), Ai(record, "input_hash"), Ai(record, "output_hash")));
        Assert.DoesNotContain("Dana", record.GetRawText());
    }

    [Fact]
    public void TheEventLogGetsTheRecordUnderAnIdOfItsOwn()
    {
        RobotJob.Set("EVENT_LOG_ENABLED", "true");
        RobotJob.Set("EVENT_LOG_ALL_EVENTS", "true");
        using var trace = new TraceSession();
        Assert.Null(_job.Invoke(Sample(), new() { ["in_Prompt"] = Prompt, ["in_Simulate"] = "completed" }));
        var item = Assert.Single(trace.Events, item => item.EventId == 172);
        Assert.Contains("\r\nAI call: completed\r\nModel: demo-model\r\n", (string)item.Payload![0]!);
    }

    // The event log and the output take only runs and tests until the operator allows all events there.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADestinationForRunsNeedsAllEventsForAnAiRecord(bool all)
    {
        var memory = new Memory();
        var write = new WriteAiAuditRecord { Outcome = AiCallOutcome.Completed, Provider = "example", RequireRecord = true };
        var error = _job.Run(new Sequence { Activities = { new SuperInitialize(), write } }, new SecurityEventForwarder(
            new SecuritySettings { Enabled = true, Destinations = [new(memory.Open, AllEvents: all, Traced: true)] }));
        Assert.Equal(all ? 1 : 0, memory.Records.Count(record => record.Kind() == "ai.call"));
        Assert.Equal(all ? 0 : 1, _job.Messages.Count(line => line.Contains("SUPER-D008") && line.Contains("AllEvents")));
        Assert.Equal(all, error == null);
        Assert.Equal(all, error?.Message.Contains("AllEvents") != true);
    }

    // ETW accepts nothing, so the call counts as not recorded and the finally block reports it again.
    [Fact]
    public void ACallThatOnlyEtwGotIsWrittenThereOnce()
    {
        RobotJob.Set("FILE_DIRECTORY", null);
        RobotJob.Set("EVENT_LOG_ENABLED", "true");
        RobotJob.Set("EVENT_LOG_ALL_EVENTS", "true");
        using var trace = new TraceSession();
        var call = new AiCall { Outcome = AiCallOutcome.Failed, Tool = "lookup" };
        var results = new List<bool>();
        Assert.Null(_job.Run(new Sequence { Activities = { new SuperInitialize(), new ReportTwice(call, results) } }));
        Assert.Equal([false, false], results);
        Assert.Single(trace.Events, item => item.EventId == 172);
    }

    private sealed class ReportTwice(AiCall call, List<bool> results) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context)
        {
            for (int i = 0; i < 2; i++) results.Add(SuperExtensions.TryRecordAiCall(context, this, call));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OtherSinksGetTheSameRecordOnceWhateverTheForwarderPublishes(bool registeredSinks)
    {
        var (file, sink) = (new Memory(), new Registered());
        var forwarder = new SecurityEventForwarder(new SecuritySettings
        {
            Enabled = true, Destinations = [new(file.Open)], RegisteredSinks = registeredSinks, Map = SecurityActivityMap.Parse(null)
        });
        var write = new WriteAiAuditRecord { Outcome = AiCallOutcome.Canceled, Tool = "lookup", RequireRecord = true };
        WorkflowViewState.SetIdRef(write, "WriteAiAuditRecord_1");
        Assert.Null(Run(new Sequence { DisplayName = "Main", Activities = { write } }, [forwarder, sink]));
        var record = Assert.Single(file.Actions);
        Assert.Equal("WriteAiAuditRecord_1", record.Text(SecurityRecord.ActivityIdRef));
        Assert.Equal(record.Text(Security + "id"), Assert.Single(sink.Records, item => item.Kind() == "ai.call").Text(Security + "id"));
    }

    [Fact]
    public void AForwarderThatIsOffLeavesTheRecordToTheOtherSinks()
    {
        var sink = new Registered();
        var write = new WriteAiAuditRecord { Outcome = AiCallOutcome.Completed, Provider = "example", RequireRecord = true };
        Assert.Null(Run(new Sequence { Activities = { write } }, [new SecurityEventForwarder(new SecuritySettings()), sink]));
        Assert.Single(sink.Records);
        Assert.IsType<InvalidOperationException>(Run(new Sequence { Activities = { write } }, [new SecurityEventForwarder(new SecuritySettings())]));
    }

    private sealed class Registered : IActivityExtension, IRunRecordSink
    {
        private readonly List<string> _records = [];
        internal JsonElement[] Records => [.. _records.Select(Produced)];
        public string Name => nameof(Registered);
        public bool AppliesTo(Activity activity) => false;
        public void OnActivityStarted(ExtensionExecutionContext context) { }
        public void OnActivityClosed(ExtensionExecutionContext context) { }
        public void EnqueueRecord(SinkEvent record) => _records.Add(record.Properties["Record"]);
    }
}
