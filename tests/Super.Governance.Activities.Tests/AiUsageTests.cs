using System.Activities;
using System.Activities.Statements;
using System.Data;
using System.Text.Json;
using Super.Audit.Activities;
using Super.Diagnostics.Activities;
using Super.Extensions;
using Super.Json.Activities;
using Super.TestFixtures;
using UiPath.Activities.System.Jobs;
using UiPath.IntegrationService.Activities.Runtime.Activities;
using UiPath.IntelligentOCR.StudioWeb.Activities;
using UiPath.Web.Activities.Http;
using Xunit;
using static Super.Governance.Activities.Tests.AiUsageJob;
using Names = Super.Extensions.TelemetryConventions;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.Governance.Activities.Tests;

public sealed class AiUsageTests : IDisposable
{
    private readonly AiUsageJob _job = new();

    public void Dispose() => _job.Dispose();

    private static long Long(JsonElement item, string name) => item.GetProperty(name).GetInt64();
    private static decimal Unit(JsonElement usage, string code) => usage.GetProperty("units").GetProperty(code).GetDecimal();
    private (string? Name, string? Kind, long Calls)[] Groups => _job.Usage.GetProperty("groups").EnumerateArray()
        .Select(item => (item.GetProperty("name").GetString(), item.GetProperty("kind").GetString(), Long(item, "calls"))).ToArray();

    [Theory]
    [InlineData(null, 3, 0.6)]
    [InlineData("""{"connectors":{"uipath-uipath-airdk":{"kind":"genai","units":{"AIU":2,"pltu":0.5}}}}""", 6, 1.5)]
    public void ThreeGenAiActivitiesCountThreeWithTheConfiguredUnitCost(string? catalog, double flex, double unified)
    {
        if (catalog != null) _job.Settings[GovernanceSettingKeys.AiCatalog] = catalog;
        Assert.Null(_job.Run(GenAi(), GenAi(), new WriteLine(), GenAi()));

        Assert.Equal(3, Long(_job.Usage, "calls"));
        Assert.Equal(((decimal)flex, (decimal)unified), (Unit(_job.Usage, "AIU"), Unit(_job.Usage, "PLTU")));
        Assert.Equal([("uipath-uipath-airdk", "genai", 3)], Groups);
        Assert.Contains("not billing data", _job.Usage.GetProperty("note").GetString());
        // One record after each call. The one at the end repeats the last numbers, because it is the complete one.
        Assert.Equal([(true, 1L), (true, 2L), (true, 3L), (false, 3L)], Records);
        Assert.DoesNotContain("Dana", _job.Received.Text);
        Assert.Empty(_job.Budgets);
        Assert.False(Directory.Exists(_job.Directory));
    }

    [Fact]
    public void TheJobSpanHasTheUsageWithoutTheRunSummary()
    {
        Assert.Null(_job.Run(GenAi(), new AskModel(AskModel.Call(cost: 0.25m))));
        var span = _job.Received.Spans[^1].Attributes.ToDictionary(item => item.Key, item => item.Value);
        Assert.DoesNotContain(Names.RunSummary, span.Keys);
        Assert.Equal((2L, 100L, 20L), (span[Names.RunAiCalls], span[Names.RunAiInputTokens], span[Names.RunAiOutputTokens]));
        Assert.Equal((1d, 0.2d, 0.25d), (span[Names.RunAiUnitsPrefix + "aiu"], span[Names.RunAiUnitsPrefix + "pltu"], span[Names.RunAiCostPrefix + "usd"]));
        Assert.True((double)span[Names.RunAiDurationMs] >= 2000);
        Assert.DoesNotContain(Names.RunAiBudgetUsedUp, span.Keys);
    }

    [Fact]
    public void TheRunSummaryHasTheSameUsage()
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"job":{"calls":9}}""";
        var read = new List<string>();
        Assert.Null(_job.Run([GenAi(), new AskModel(AskModel.Call())], [new RunSummaryExtension(), new Reader(read)]));
        string text = Assert.Single(read);
        Assert.Empty(JsonSchemaValidator.Validate(text, AiUsageData.Read("summary.schema.json")));
        using var summary = JsonDocument.Parse(text);
        Assert.Equal(_job.Usage.GetRawText(), summary.RootElement.GetProperty("ai").GetRawText());
        // The span has the attributes of both sources.
        var span = _job.Received.Spans[^1].Attributes.ToDictionary(item => item.Key, item => item.Value);
        Assert.Equal((2L, false), (span[Names.RunAiCalls], span[Names.RunAiBudgetUsedUp]));
        Assert.Contains(Names.RunSummary, span.Keys);
    }

    [Fact]
    public void ARunWithoutAiSendsNoUsageRecordAndAZeroOnTheSpan()
    {
        Assert.Null(_job.Run(new WriteLine()));
        Assert.Empty(_job.Received.Records(AiUsageReport.Kind));
        Assert.Equal([(Names.RunAiCalls, 0L)], _job.Received.Spans[^1].Attributes
            .Where(item => item.Key.Contains("run.ai.")).Select(item => (item.Key, (long)item.Value)));
    }

    [Fact]
    public void OtherConnectorsAndUnreadableDesignsAreNotAiUse()
    {
        ConnectorActivity Step(string? design, string? type = null) => new() { Configuration = design, UiPathActivityTypeId = type };
        Activity[] Steps() => [Step(Design("uipath-salesforce-sfdc")), Step(null), Step("not base64"), Step("QUJD"),
            Step(Design("uipath-openai-openai")), Step(null, "0f0f0f0f-0000-0000-0000-000000000001")];
        Assert.Null(_job.Run(Steps()));
        Assert.Equal([("uipath-openai-openai", "model", 1)], Groups);

        _job.Settings[GovernanceSettingKeys.AiCatalog] = """{"connectors":{"0f0f0f0f-0000-0000-0000-000000000001":{"kind":"genai"}}}""";
        Assert.Null(_job.Run(Steps()));
        Assert.Equal(2, Long(_job.Usage, "calls"));
    }

    [Fact]
    public void OnlyRequestsToAListedHostCountAndTheAddressStaysPrivate()
    {
        NetHttpRequest Request(string? url, bool fails = false) => new() { RequestUrl = new InArgument<string>(_ => url), Fails = fails };
        _job.Settings[GovernanceSettingKeys.AiCatalog] = """{"hosts":{"models.contoso.test":{}}}""";
        Assert.Null(_job.Run(Request("https://api.openai.com/v1/responses?key=private-text"), Request("https://dana.openai.azure.com/openai/v1"),
            Swallow(Request("http://localhost:11434/api/chat", fails: true)), Request("MODELS.contoso.test/v1"),
            Request("https://eu-west4-aiplatform.googleapis.com/v1"), Request("http://localhost:8080/"), Request("https://api.openai.com.example.test/"),
            Request("https://example.test/api.openai.com"), Request(null), Request("ftp://api.openai.com/"), Request("::")));
        Assert.Equal(["*-aiplatform.googleapis.com", "*.openai.azure.com", "api.openai.com", "localhost:11434", "models.contoso.test"],
            Groups.Select(item => item.Name).Order(StringComparer.Ordinal));
        Assert.Equal(5, Long(_job.Usage, "calls"));
        Assert.DoesNotContain("private-text", _job.Received.Text);
        Assert.DoesNotContain("dana", _job.Received.Text);
    }

    [Fact]
    public void OnlyListedAgentsAndDocumentsWithTheirUnitsCount()
    {
        RunJob Start(string name) => new() { ProcessName = new InArgument<string>(_ => name) };
        Activity[] Steps() => [Start("Triage agent"), Start("Nightly import"), new ExtractDocumentDataWithDocumentData<DataTable>()];
        Assert.Null(_job.Run(Steps()));
        Assert.Equal([("UiPath.IntelligentOCR.StudioWeb.Activities.ExtractDocumentDataWithDocumentData`1", "document", 1)], Groups);
        Assert.Equal(1, Unit(_job.Usage, "AIU"));

        _job.Settings[GovernanceSettingKeys.AiCatalog] = """{"agents":["triage AGENT"]}""";
        Assert.Null(_job.Run(Steps()));
        Assert.Contains(("UiPath.Activities.System.Jobs.RunJob", "agent", 1), Groups);
        Assert.Equal(2, Long(_job.Usage, "calls"));
    }

    [Fact]
    public void FailedCallsCountAndStepsThatNeverRanDoNot()
    {
        var race = new Pick
        {
            Branches =
            {
                new PickBranch { Trigger = new Delay { Duration = TimeSpan.FromMilliseconds(50) } },
                new PickBranch { Trigger = new Delay { Duration = TimeSpan.FromMinutes(5) }, Action = GenAi() }
            }
        };
        Assert.Null(_job.Run(Swallow(GenAi(fails: true)), race, new If { Condition = false, Then = GenAi() }));
        Assert.Equal(1, Long(_job.Usage, "calls"));
        Assert.True(_job.Usage.GetProperty("durationMs").GetDouble() > 0);
    }

    [Fact]
    public void AReportOfAStepThatTheCounterSeesIsNotASecondCall()
    {
        string type = typeof(AskModel).FullName!;
        _job.Settings[GovernanceSettingKeys.AiCatalog] = """{"activities":{"TYPE":{"kind":"model","units":{"AIU":4}}}}""".Replace("TYPE", type);
        // The first step reports nothing, the second its one call and the third both of its calls.
        Assert.Null(_job.Run(new AskModel(), new AskModel(AskModel.Call(1, 2)), new AskModel(AskModel.Call(10, 20), AskModel.Call(100, 200))));
        Assert.Equal((4L, 111L, 222L), (Long(_job.Usage, "calls"), Long(_job.Usage, "inputTokens"), Long(_job.Usage, "outputTokens")));
        Assert.Equal(12, Unit(_job.Usage, "AIU"));
        Assert.Equal([(type, "model", 4)], Groups);
        // The reported durations replace those of the steps.
        Assert.InRange(_job.Usage.GetProperty("durationMs").GetDouble(), 6000, 7999);
    }

    // The same call in a catch and a finally block, and one that no sink accepts, count once.
    [Fact]
    public void OneAiCallCountsOnceHoweverOftenItIsReported()
    {
        var call = AskModel.Call();
        Assert.Null(_job.Run(new AskModel(call, call)));
        Assert.Equal(1, Long(_job.Usage, "calls"));
    }

    [Fact]
    public void AnAuditRecordDescribesTheCallOfTheStepBeforeIt()
    {
        WriteAiAuditRecord Audit(AiCallOutcome outcome = AiCallOutcome.Completed) =>
            new() { Outcome = outcome, Provider = "example", InputTokens = outcome == AiCallOutcome.Completed ? new(40L) : new() };
        Assert.Null(_job.Run(GenAi(), Audit(), GenAi(), Audit(), Audit(AiCallOutcome.Blocked)));
        Assert.Equal((2L, 80L), (Long(_job.Usage, "calls"), Long(_job.Usage, "inputTokens")));

        // Nothing else saw this call.
        Assert.Null(_job.Run(new WriteLine(), Audit()));
        Assert.Equal((1L, 40L), (Long(_job.Usage, "calls"), Long(_job.Usage, "inputTokens")));
        Assert.Equal([(typeof(WriteAiAuditRecord).FullName, "model", 1)], Groups);
    }

    private static WriteAiAuditRecord Record(string? model = null, string? operation = null, string? tool = null, string? agent = null,
        AiCallOutcome outcome = AiCallOutcome.Completed) => new()
    {
        Outcome = outcome, Provider = "example", Model = model, Operation = operation, Tool = tool, Agent = agent, InputTokens = new(10L)
    };

    [Fact]
    public void StepsThatNobodyDescribedDoNotHideLaterCalls()
    {
        // Only the last step can be meant by the first record.
        Assert.Null(_job.Run(GenAi(), GenAi(), GenAi(), Record("other"), Record("other"), Record("other")));
        Assert.Equal((5L, 30L), (Long(_job.Usage, "calls"), Long(_job.Usage, "inputTokens")));

        // The steps between are calls of the workflow that Super does not see.
        static Activity Document() => new ExtractDocumentDataWithDocumentData<DataTable>();
        Assert.Null(_job.Run(Document(), new WriteLine(), Record(), Document(), new WriteLine(), Record("own-model", "chat")));
        Assert.Equal(4, Long(_job.Usage, "calls"));

        // Another listed step has reported its call itself.
        Assert.Null(_job.Run(GenAi(), new AskModel(AskModel.Call()), Record("other")));
        Assert.Equal(3, Long(_job.Usage, "calls"));
    }

    [Fact]
    public void ARecordOfAnotherKindOfCallIsACallOfItsOwn()
    {
        Assert.Null(_job.Run(GenAi(), Record(operation: "execute_tool", tool: "lookup"), Record(agent: "Triage"), Record("demo-model", "chat")));
        Assert.Equal(3, Long(_job.Usage, "calls"));
        Assert.Equal([("genai", 1L), ("agent", 1), ("tool", 1)], Groups.Select(item => (item.Kind!, item.Calls)).OrderBy(item => item.Item1 != "genai").ThenBy(item => item.Item1));

        // These describe the step before them.
        _job.Settings[GovernanceSettingKeys.AiCatalog] = """{"agents":["Triage agent"]}""";
        Assert.Null(_job.Run(new ExtractDocumentDataWithDocumentData<DataTable>(), Record(operation: "document"),
            new RunJob { ProcessName = new InArgument<string>(_ => "Triage agent") }, Record("demo-model", agent: "Triage")));
        Assert.Equal((2L, 20L), (Long(_job.Usage, "calls"), Long(_job.Usage, "inputTokens")));
    }

    [Fact]
    public void ARecordFindsItsStepInACatchAndInItsOwnParallelBranch()
    {
        var failure = new TryCatch
        {
            Try = new Sequence { Activities = { GenAi(fails: true) } },
            Catches = { new Catch<Exception> { Action = new ActivityAction<Exception> { Handler = Record("demo-model", outcome: AiCallOutcome.Failed) } } }
        };
        Assert.Null(_job.Run(failure));
        Assert.Equal((1L, 10L), (Long(_job.Usage, "calls"), Long(_job.Usage, "inputTokens")));

        static Activity Branch() => new Sequence
        {
            Activities = { GenAi(), new Delay { Duration = TimeSpan.FromMilliseconds(50) }, Record("demo-model") }
        };
        Assert.Null(_job.Run(new Parallel { Branches = { Branch(), Branch() } }));
        Assert.Equal(2, Long(_job.Usage, "calls"));
        Assert.Null(_job.Run(new ParallelForEach<int> { Values = new InArgument<IEnumerable<int>>(_ => new[] { 1, 2, 3 }), Body = new ActivityAction<int> { Handler = Branch() } }));
        Assert.Equal(3, Long(_job.Usage, "calls"));
        // After the parallel steps nothing says which one is meant.
        Assert.Null(_job.Run(new Parallel { Branches = { GenAi(), GenAi() } }, Record("demo-model")));
        Assert.Equal(3, Long(_job.Usage, "calls"));
    }

    [Fact]
    public void AListedStepThatOnlyReportsABlockedCallMadeNone()
    {
        static AiCall Blocked() => new() { Outcome = AiCallOutcome.Blocked, Verdict = "block" };
        _job.Settings[GovernanceSettingKeys.AiCatalog] = """{"activities":{"TYPE":{"kind":"model","units":{"AIU":1}}}}""".Replace("TYPE", typeof(AskModel).FullName);
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"job":{"calls":1}}""";
        var step = new AskModel(AskModel.Call());
        Assert.Null(_job.Run(new AskModel(Blocked()), step));
        Assert.Equal((1, 1L, 1m), (step.Made, Long(_job.Usage, "calls"), Unit(_job.Usage, "AIU")));

        // The call after or before the blocked one counts.
        _job.Settings.Remove(GovernanceSettingKeys.AiBudget);
        Assert.Null(_job.Run(new AskModel(Blocked(), AskModel.Call()), new AskModel(AskModel.Call(), Blocked())));
        Assert.Equal((2L, 2m), (Long(_job.Usage, "calls"), Unit(_job.Usage, "AIU")));
    }

    [Fact]
    public void CostsStayInTheirCurrencyAndBadNumbersAreIgnored()
    {
        Assert.Null(_job.Run(new AskModel(AskModel.Call(cost: 0.5m), AskModel.Call(cost: 0.25m, currency: "usd"), AskModel.Call(cost: 1m, currency: "EUR"),
            AskModel.Call(cost: 2m, currency: null), AskModel.Call(cost: 3m, currency: "Dana Example"), AskModel.Call(-5, long.MaxValue, cost: -1m),
            AskModel.Call(0, long.MaxValue, cost: decimal.MaxValue, currency: "ZZZ"))));
        var cost = _job.Usage.GetProperty("cost").EnumerateObject().ToDictionary(item => item.Name, item => item.Value.GetDecimal());
        Assert.Equal((0.75m, 1m, 5m), (cost["USD"], cost["EUR"], cost["XXX"]));
        Assert.Equal((7L, 500L, long.MaxValue), (Long(_job.Usage, "calls"), Long(_job.Usage, "inputTokens"), Long(_job.Usage, "outputTokens")));
        Assert.DoesNotContain("Dana", _job.Usage.GetRawText());
    }

    [Fact]
    public void UsageIsSentWhileTheJobRunsButNotAfterEveryCall()
    {
        var read = new List<int>();
        Assert.Null(_job.Run([GenAi(), new Observe(_ => read.Add(_job.Received.Records(AiUsageReport.Kind).Length)), GenAi(), GenAi()],
            [_job.Extension(TimeSpan.FromMinutes(1))], count: false));
        Assert.Equal([1], read);
        Assert.Equal([(true, 1L), (false, 3L)], Records);
    }

    [Fact]
    public async Task EveryRunWithUsageEndsWithACompleteRecord()
    {
        // The first call is always sent, so a run with one call has nothing new at its end.
        Assert.Null(_job.Run([GenAi()], [_job.Extension(TimeSpan.FromMinutes(1))], count: false));
        Assert.Equal([(true, 1L), (false, 1L)], Records);

        using (var run = CodedRun.Begin("Main", extensions: [_job.Extension(TimeSpan.FromMinutes(1)), _job.Received]))
        {
            run.TryRecordAiCall(AskModel.Call());
            run.Complete();
        }
        Assert.Equal([(true, 1L), (false, 1L)], Records.Skip(2));

        // Each part of a suspended job has a record of its own.
        Assert.Null(await _job.RunParts(2, () => [GenAi(), new WaitForSignal(), new WriteLine()]));
        Assert.Equal([(true, 1L), (false, 1L)], Records.Skip(4));
    }

    private (bool Partial, long Calls)[] Records => _job.Received.Records(AiUsageReport.Kind)
        .Select(item => (item.GetProperty("partial").GetBoolean(), Long(item.GetProperty("ai"), "calls"))).ToArray();

    [Theory]
    [InlineData("""{"activities":{"TYPE":null}}""")]
    [InlineData("""{"activities":{"TYPE":{"kind":"model","hostIn":"DisplayName"}}}""")]
    [InlineData("""{"activities":{"TYPE":{"kind":"model","agentIn":"DisplayName"}}}""")]
    [InlineData("""{"activities":{"TYPE":{"kind":"connector","connectorIn":"DisplayName"}}}""")]
    [InlineData("""{"activities":{"TYPE":{"kind":"model"}}}""")]
    public void AStepThatReportsItselfLeavesNothingBehind(string catalog)
    {
        _job.Settings[GovernanceSettingKeys.AiCatalog] = catalog.Replace("TYPE", typeof(AskModel).FullName);
        int waiting = -1;
        Assert.Null(_job.Run([.. Enumerable.Range(0, 6).Select(_ => new AskModel(AskModel.Call())),
            new Observe(context => waiting = ((AiUsageCounter)SuperExtensions.TryDispatcherFor(context)!.AiUsageState!).Waiting)]));
        Assert.Equal((0, 6L), (waiting, Long(_job.Usage, "calls")));
    }

    [Fact]
    public void ManyKindsOfCallsKeepTheRecordShort()
    {
        _job.Settings[GovernanceSettingKeys.AiCatalog] = "{\"connectors\":{" + string.Join(',', Enumerable.Range(1, 15).Select(i => $"\"uipath-test-{i:00}\":{{\"kind\":\"model\"}}")) + "}}";
        Assert.Null(_job.Run(Enumerable.Range(1, 15).Select(i => (Activity)new ConnectorActivity { Configuration = Design($"uipath-test-{i:00}") }).ToArray()));
        Assert.Equal(11, Groups.Length);
        Assert.Contains(("other", "other", 5), Groups);
        Assert.Equal(15, Groups.Sum(item => item.Calls));
    }

    [Theory]
    [InlineData("SUPER_DISABLED", "true")]
    [InlineData("SUPER_DISABLED_EXTENSIONS", "Super.Governance.Activities.AiUsageExtension")]
    public void AnOperatorCanTurnItOff(string variable, string value)
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"job":{"calls":0}}""";
        Environment.SetEnvironmentVariable(variable, value);
        try
        {
            var step = new AskModel(AskModel.Call());
            Assert.Null(_job.Run(step, GenAi()));
            Assert.Equal(1, step.Made);
            Assert.Empty(_job.Received.Records(AiUsageReport.Kind));
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    [Fact]
    public void CallersNeedNeitherThisPackageNorSuperInitialize()
    {
        var step = new AskModel(AskModel.Call());
        Assert.Null(_job.Run([step], [], count: false));
        Assert.Equal(1, step.Made);
        step = new AskModel(AskModel.Call());
        WorkflowInvoker.Invoke(step);
        Assert.Equal(1, step.Made);
    }

    [Fact]
    public void ADefectInTheCounterDoesNotBreakTheJob()
    {
        var step = new AskModel(AskModel.Call());
        AiUsage? read = new();
        Assert.Null(_job.Run([step, new Observe(context => read = SuperExtensions.ReadAiUsage(context))], [new BrokenCounter()], count: false));
        Assert.Equal((1, null), (step.Made, read));
        Assert.Contains(_job.Log, line => line.Contains("SUPER-D005"));
        Assert.DoesNotContain(_job.Log, line => line.Contains("Dana"));
    }

    [Fact]
    public async Task StepsInParallelAreAllCounted()
    {
        var run = CodedRun.Begin("Main", extensions: [_job.Extension(), _job.Received]);
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() => run.TryRecordAiCall(AskModel.Call(1, 1)))));
        run.Complete();
        run.Dispose();
        Assert.Equal((40L, 40L), (Long(_job.Usage, "calls"), Long(_job.Usage, "inputTokens")));
    }

    private sealed class BrokenCounter : IAiUsageSource
    {
        private static Exception Defect => new InvalidOperationException("Dana");
        public string Name => "Broken counter";
        public bool AppliesTo(Activity activity) => false;
        void IAiUsageSource.Report(ExtensionDispatchTrackingParticipant owner, System.Activities.Tracking.ActivityInfo step, AiCall call) => throw Defect;
        void IAiUsageSource.EnsureBudget(ExtensionDispatchTrackingParticipant owner, string? step) => throw Defect;
        AiUsage IAiUsageSource.Read(ExtensionDispatchTrackingParticipant owner) => throw Defect;
        string? IAiUsageSource.Save(ExtensionDispatchTrackingParticipant owner) => throw Defect;
        void IAiUsageSource.Finish(ExtensionDispatchTrackingParticipant owner) => throw Defect;
    }

    private sealed class Reader(List<string> summaries) : IActivityExtension, IRunRecordSink
    {
        public string Name => "Reader";
        public bool AppliesTo(Activity activity) => false;
        public void EnqueueRecord(SinkEvent record)
        {
            if (record.Name == TelemetrySchema.Prefix + "job.summary") summaries.Add(record.Properties["Record"]);
        }
    }
}

internal sealed class Observe(Action<CodeActivityContext> read) : CodeActivity
{
    protected override void Execute(CodeActivityContext context) => read(context);
}
