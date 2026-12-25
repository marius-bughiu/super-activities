using System.Activities;
using System.Activities.Statements;
using System.Text.Json;
using Super.Audit.Activities;
using Super.Extensions;
using Super.Governance.Activities;
using Super.TestFixtures;
using Xunit;
using static Super.Extensions.TelemetryConventions;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>The AI usage of a job in the destinations of the forwarder.</summary>
public sealed class AiUsageTests : IDisposable
{
    private readonly RobotJob _job = new();

    public void Dispose() => _job.Dispose();

    private static WriteAiAuditRecord Call() => new()
    {
        Outcome = AiCallOutcome.Completed, Provider = "example", Model = "demo-model", InputTokens = new(400L), OutputTokens = new(50L),
        Cost = new(0.25m), CostCurrency = new("USD")
    };

    private static double Number(JsonElement record, string name) => record.GetProperty(name).GetDouble();

    [Fact]
    public void TheFileAndTheEventLogGetTheUsageOfTheRun()
    {
        RobotJob.Set("EVENT_LOG_ENABLED", "true");
        RobotJob.Set("EVENT_LOG_ALL_EVENTS", "true");
        using var trace = new TraceSession();
        var root = new Sequence { Activities = { new SuperInitialize(), Call(), Call() } };
        SecurityEventForwarder forwarder;
        using (new RuntimeScope(null, new RunConfiguration())) forwarder = new();
        Assert.Null(_job.Run(root, forwarder, new AiUsageExtension()));

        var record = Assert.Single(_job.Records, item => item.Kind() == "ai.usage");
        Assert.Equal((2, 800, 100, 0.5), (Number(record, RunAiCalls), Number(record, RunAiInputTokens), Number(record, RunAiOutputTokens), Number(record, RunAiCostPrefix + "usd")));
        Assert.Equal(("Reported", _job.Id.ToString("D")), (record.Outcome(), record.Text(JobKey)));
        Assert.False(record.TryGetProperty(RunAiBudgetUsedUp, out _));
        Assert.Contains("\r\nAI calls: 2\r\n", (string)Assert.Single(trace.Events, item => item.EventId == 191).Payload![0]!);
    }

    [Fact]
    public void OtherSinksGetTheUsageRecordsAndARunWithoutAiHasNone()
    {
        var (file, sink) = (new Memory(), new Names());
        Assert.Null(Run(new Sequence { Activities = { Call() } }, [Forwarder(file), new AiUsageExtension(), sink]));
        Assert.Equal(["ai.call", "ai.usage"], file.Actions.Select(record => record.Kind()));
        // One record after the first call and the complete one at the end. The security event of the usage is not for them.
        const string usage = TelemetrySchema.Prefix + "ai.usage";
        Assert.Equal([usage, SecurityRecord.Name, usage], sink.Received);

        file = new();
        Assert.Null(Run(new Sequence { Activities = { new WriteLine() } }, [Forwarder(file), new AiUsageExtension()]));
        Assert.Empty(file.Actions);
    }

    [Fact]
    public void RegisteredSinksDoNotGetTheRecordsTwice()
    {
        RobotJob.Set("REGISTERED_SINKS", "true");
        var sink = new Names();
        SecurityEventForwarder forwarder;
        AiUsageExtension counter;
        var budget = new RobotJob.Reader(new() { [GovernanceSettingKeys.AiBudget] = """{"job":{"calls":1}}""" }, []);
        using (new RuntimeScope(null, new RunConfiguration(budget))) (forwarder, counter) = (new(), new());
        Assert.Null(_job.Run(new Sequence { Activities = { new SuperInitialize(), Call(), Call() } }, forwarder, counter, sink));

        // The other sinks have the whole usage document instead of the event ai.usage.
        Assert.Equal(["ai.budget", "ai.call", "ai.call"], sink.Kinds.Where(kind => kind.StartsWith("ai.")).Order());
        Assert.Equal(["ai.budget", "ai.call", "ai.call", "ai.usage"], _job.Records.Select(record => record.Kind()).Where(kind => kind.StartsWith("ai.")).Order());
    }

    [Fact]
    public async Task EachPartOfASuspendedJobReportsItsOwnUsage()
    {
        var (store, file) = (new MemoryInstanceStore(), new Memory());
        var root = new Sequence { Activities = { Call(), Call(), new Pause(), Call() } };
        Guid id = default;
        for (int part = 1; part <= 2; part++)
        {
            var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var app = new WorkflowApplication(root) { InstanceStore = store, Idle = _ => idle.TrySetResult(), Unloaded = _ => unloaded.TrySetResult() }
                .UseSuperExtensions(root, [Forwarder(file), new AiUsageExtension()]);
            if (part == 1)
            {
                id = app.Id;
                app.Run(Limit);
                await idle.Task.WaitAsync(Limit);
                app.Unload(Limit);
            }
            else
            {
                app.Load(id, Limit);
                app.ResumeBookmark(nameof(Pause), null, Limit);
            }
            await unloaded.Task.WaitAsync(Limit);
        }
        Assert.Equal([2d, 1d], file.Records.Where(record => record.Kind() == "ai.usage").Select(record => Number(record, RunAiCalls)));
    }

    private sealed class Names : IActivityExtension, IRunRecordSink
    {
        internal List<string> Received { get; } = [];
        public string Name => nameof(Names);
        public bool AppliesTo(Activity activity) => false;
        internal List<string> Kinds { get; } = [];
        public void EnqueueRecord(SinkEvent record)
        {
            Received.Add(record.Name);
            if (record.Name == SecurityRecord.Name) Kinds.Add(JsonSerializer.Deserialize<JsonElement>(record.Properties["Record"]).Kind());
        }
    }

    private sealed class Pause : NativeActivity
    {
        protected override bool CanInduceIdle => true;
        protected override void Execute(NativeActivityContext context) => context.CreateBookmark(nameof(Pause));
    }
}
