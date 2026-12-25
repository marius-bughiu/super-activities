using System.Activities;
using System.Activities.Statements;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.Json.Activities;
using Super.Shared;
using Super.TestFixtures;
using Xunit;
using static Super.Governance.Activities.Tests.AiUsageJob;

namespace Super.Governance.Activities.Tests;

public sealed class AiBudgetTests : IDisposable
{
    private readonly AiUsageJob _job = new();

    public void Dispose() => _job.Dispose();

    private string[] Warnings(string code) => _job.Log.Where(line => line.Contains(code)).ToArray();

    private static T Attribute<T>(JsonElement record, string name) =>
        record.GetProperty(TelemetrySchema.Prefix + "ai." + name).Deserialize<T>()!;

    private static AskModel Ask(int calls = 1, decimal? cost = null) => new(Enumerable.Range(0, calls).Select(_ => AskModel.Call(cost: cost)).ToArray());

    [Theory]
    [InlineData("""{"job":{"calls":2}}""", "job.calls", 2, 2)]
    [InlineData("""{"job":{"tokens":150}}""", "job.tokens", 150, 240)]
    [InlineData("""{"job":{"units":{"aiu":2}}}""", "job.units.AIU", 2, 2)]
    [InlineData("""{"job":{"cost":{"usd":0.5}}}""", "job.cost.USD", 0.5, 0.5)]
    [InlineData("""{"process":{"calls":2}}""", "process.calls", 2, 2)]
    public void TheNextCallFailsWithATypedExceptionAndOneSecurityEvent(string budget, string name, double limit, double used)
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = budget;
        _job.Settings[GovernanceSettingKeys.AiCatalog] = """{"activities":{"TYPE":{"kind":"model","units":{"AIU":1}}}}""".Replace("TYPE", typeof(AskModel).FullName);
        AskModel[] steps = [Ask(cost: 0.25m), Ask(cost: 0.25m), Ask(), Ask()];
        var error = Assert.IsType<AiBudgetExceededException>(_job.Run(steps[0], steps[1], Swallow(steps[2]), steps[3]));

        Assert.Equal((name, (decimal)limit, (decimal)used), (error.Budget, error.Limit, error.Used));
        // Studio treats every exception except BusinessRuleException as an application exception.
        Assert.IsAssignableFrom<InvalidOperationException>(error);
        Assert.Equal([1, 1, 0, 0], steps.Select(step => step.Made));
        var record = Assert.Single(_job.Budgets);
        // The call that went beyond a limit was already reported. The next one only fails.
        Assert.Equal((name, (decimal)limit, (decimal)used, used > limit ? "observed" : "refused"), (Attribute<string>(record, "budget_name"),
            Attribute<decimal>(record, "budget_limit"), Attribute<decimal>(record, "budget_used"), Attribute<string>(record, "budget_action")));
        Assert.Contains(name, Assert.Single(Warnings("SUPER-D032")));
        Assert.True(_job.Usage.GetProperty("budgets")[0].GetProperty("usedUp").GetBoolean());
        Assert.Equal(true, _job.Received.Spans[^1].Attributes.Single(item => item.Key == TelemetryConventions.RunAiBudgetUsedUp).Value);
    }

    [Fact]
    public void AnActivityOfUiPathGoesOnAndIsReportedOnce()
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"job":{"calls":1,"units":{"AIU":2}}}""";
        Assert.Null(_job.Run(GenAi(), GenAi(), GenAi(), GenAi()));
        Assert.Equal(4, _job.Usage.GetProperty("calls").GetInt64());
        // The limit itself is still within the budget.
        Assert.Equal([("job.calls", 2m, "observed"), ("job.units.AIU", 3m, "observed")], _job.Budgets.Select(item => (Attribute<string>(item, "budget_name"), Attribute<decimal>(item, "budget_used"), Attribute<string>(item, "budget_action"))));
        Assert.Equal(2, Warnings("SUPER-D032").Length);
    }

    [Fact]
    public void AZeroBudgetAllowsNoCall()
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"job":{"calls":0}}""";
        var step = Ask();
        Assert.Equal(0, Assert.IsType<AiBudgetExceededException>(_job.Run(step)).Used);
        Assert.Equal(0, step.Made);
    }

    [Theory]
    [InlineData("""{"job":{"calls":9}}""", 2)]
    [InlineData("""{"job":{"calls":1}}""", 1)]
    [InlineData("""{"job":{"tokens":1}}""", 1)]
    [InlineData("", 2)]
    [InlineData(null, 2)]
    public void AProjectCanOnlyTightenTheBudgetOfTheOperator(string? project, int calls)
    {
        if (project != null) _job.Settings[GovernanceSettingKeys.AiBudget] = project;
        // Neither the project nor its assets can use the key of the operator.
        _job.Settings[GovernanceSettingKeys.AiBudgetLimit] = """{"job":{"calls":100}}""";
        _job.Machine[GovernanceSettingKeys.AiBudgetLimit] = """{"job":{"calls":2}}""";
        var step = Ask(5);
        Assert.IsType<AiBudgetExceededException>(_job.Run(step));
        Assert.Equal(calls, step.Made);

        // A variable of the account cannot raise the limit in the file of the administrator either.
        Environment.SetEnvironmentVariable("SUPER_GOVERNANCE_AI_BUDGET_LIMIT", """{"job":{"calls":50}}""");
        step = Ask(5);
        Assert.IsType<AiBudgetExceededException>(_job.Run(step));
        Assert.Equal(calls, step.Made);
    }

    [Theory]
    [InlineData("""{"job":{"calls":9}}""", 2, true)]
    [InlineData("""{"job":{"calls":1}}""", 1, false)]
    [InlineData(null, 2, false)]
    public void TheSignedPolicyLimitsTheProjectAndTheMachine(string? project, int calls, bool overrides)
    {
        using var fixture = new PolicyFixture();
        fixture.Publish(new Dictionary<string, object> { [GovernanceSettingKeys.AiBudgetLimit] = new { job = new { calls = 2 } } });
        foreach (var (key, value) in fixture.Machine) _job.Machine[key] = value;
        _job.Machine[GovernanceSettingKeys.AiBudgetLimit] = """{"job":{"calls":7},"process":{"calls":90}}""";
        _job.UseMachine();
        if (project != null) _job.Settings[GovernanceSettingKeys.AiBudget] = project;
        var step = Ask(5);
        var invoker = new WorkflowInvoker(new Sequence { Activities = { new SuperInitialize(), step } });
        invoker.Extensions.Add(_job.Host());
        // The policy also brings the counter back.
        _job.Settings[SuperExtensionsSettingKeys.AllowedExtensionTypes] = "Another.Extension";
        Assert.IsType<AiBudgetExceededException>(Record.Exception(() => invoker.Invoke(Limit)));
        Assert.Equal(calls, step.Made);
        Assert.Equal(overrides, Warnings("SUPER-D038").Any(line => line.Contains(GovernanceSettingKeys.AiBudget + " ") || line.Contains(GovernanceSettingKeys.AiBudget + ".")));
    }

    [Theory]
    [InlineData("Another.Extension", null, 5)]
    [InlineData("Another.Extension", """{"job":{"calls":2}}""", 2)]
    [InlineData(",", """{"job":{"calls":2}}""", 2)]
    [InlineData("Another.Extension", "{", 0)]
    public void TheAllowListOfAProjectCannotRemoveTheBudgetOfTheOperator(string allowed, string? limit, int calls)
    {
        if (limit != null) _job.Machine[GovernanceSettingKeys.AiBudgetLimit] = limit;
        var step = Ask(5);
        var invoker = new WorkflowInvoker(new Sequence { Activities = { new SuperInitialize(), step } });
        invoker.Extensions.Add(_job.Host());
        _job.Settings[SuperExtensionsSettingKeys.AllowedExtensionTypes] = allowed;
        var error = Record.Exception(() => invoker.Invoke(Limit));
        Assert.Equal(limit != null, error is AiBudgetExceededException);
        Assert.Equal(calls, step.Made);
    }

    [Fact]
    public void WithALimitOfTheOperatorAProjectCannotStopCountingAnActivity()
    {
        _job.Settings[GovernanceSettingKeys.AiCatalog] =
            """{"connectors":{"uipath-uipath-airdk":null,"uipath-new-model":{"kind":"model"}},"hosts":{"api.openai.com":null}}""";
        Activity[] Steps() => [GenAi(), new UiPath.IntegrationService.Activities.Runtime.Activities.ConnectorActivity { Configuration = Design("uipath-new-model") }];
        Assert.Null(_job.Run(Steps()));
        Assert.Equal(1, _job.Usage.GetProperty("calls").GetInt64());

        _job.Machine[GovernanceSettingKeys.AiBudgetLimit] = """{"job":{"calls":9}}""";
        Assert.Null(_job.Run(Steps()));
        Assert.Equal(2, _job.Usage.GetProperty("calls").GetInt64());

        // The operator can.
        _job.Machine[GovernanceSettingKeys.AiCatalogOverride] = """{"connectors":{"uipath-uipath-airdk":null}}""";
        Assert.Null(_job.Run(Steps()));
        Assert.Equal(1, _job.Usage.GetProperty("calls").GetInt64());
    }

    [Theory]
    [InlineData(GovernanceSettingKeys.AiBudget, "{secret-text")]
    [InlineData(GovernanceSettingKeys.AiBudget, """{"job":{"calls":-1}}""")]
    [InlineData(GovernanceSettingKeys.AiBudgetLimit, """{"jobs":{}}""")]
    public void ABudgetThatCannotBeReadRefusesTheCallsThatSuperControls(string key, string text)
    {
        (key == GovernanceSettingKeys.AiBudgetLimit ? _job.Machine : _job.Settings)[key] = text;
        var step = Ask();
        var error = Assert.IsType<AiBudgetExceededException>(_job.Run(GenAi(), Swallow(Ask()), step));
        Assert.Equal((AiBudgetExceededException.Unreadable, 0), (error.Budget, step.Made));
        Assert.DoesNotContain("secret-text", Assert.Single(Warnings("SUPER-D033")) + error.Message);
        var record = Assert.Single(_job.Budgets);
        Assert.Equal((AiBudgetExceededException.Unreadable, 0m, 0m, "refused"), (Attribute<string>(record, "budget_name"), Attribute<decimal>(record, "budget_limit"),
            Attribute<decimal>(record, "budget_used"), Attribute<string>(record, "budget_action")));
        Assert.Empty(Warnings("SUPER-D032"));
        // Counting goes on.
        Assert.Equal(1, _job.Usage.GetProperty("calls").GetInt64());
        Assert.False(_job.Usage.GetProperty("budgetReadable").GetBoolean());
    }

    [Fact]
    public void ACatalogThatCannotBeReadLeavesTheBuiltInList()
    {
        _job.Settings[GovernanceSettingKeys.AiCatalog] = """{"activities":[]}""";
        Assert.Null(_job.Run(GenAi(), Ask()));
        Assert.Equal(2, _job.Usage.GetProperty("calls").GetInt64());
        Assert.Single(Warnings("SUPER-D033"));
    }

    [Fact]
    public void JobsOfOneProcessShareItsBudget()
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"process":{"calls":3}}""";
        Assert.Null(_job.Run(GenAi(), Ask()));
        var step = Ask(3);
        Assert.Equal("process.calls", Assert.IsType<AiBudgetExceededException>(_job.Run(step)).Budget);
        Assert.Equal(1, step.Made);
        Assert.Equal(1, _job.Usage.GetProperty("calls").GetInt64());

        // The file name does not show the process, and its text has numbers only.
        string file = Assert.Single(Directory.GetFiles(_job.Directory));
        Assert.DoesNotContain("Invoice", file + File.ReadAllText(file));
        _job.ProcessName = "Another process";
        Assert.Null(_job.Run(Ask(3)));
        Assert.Equal(2, Directory.GetFiles(_job.Directory).Length);
    }

    [Fact]
    public void AFolderThatCannotBeUsedDoesNotStopTheJob()
    {
        File.WriteAllText(_job.Directory, "in the way");
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"process":{"calls":3},"job":{"calls":4}}""";
        var step = Ask(5);
        // The job still knows its own calls.
        var error = Assert.IsType<AiBudgetExceededException>(_job.Run(step));
        Assert.Equal(("process.calls", 3), (error.Budget, step.Made));
        string warning = Assert.Single(Warnings("SUPER-D034"));
        Assert.DoesNotContain(_job.Directory, warning);
    }

    [Fact]
    public void AFileThatACrashCutOffStillHasTheTotalBeforeIt()
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"process":{"calls":100}}""";
        decimal Used() => _job.Usage.GetProperty("budgets")[0].GetProperty("used").GetDecimal();
        Assert.Null(_job.Run(Ask(2)));
        string file = Assert.Single(Directory.GetFiles(_job.Directory));
        // A power failure cut the last line. The one before it still counts.
        File.AppendAllText(file, "{\"Calls\":9,\"Inp");
        Assert.Null(_job.Run(Ask(1)));
        Assert.Equal(3, Used());
        Assert.Single(Warnings("SUPER-D034"));
        // The next job has a whole line again.
        Assert.Null(_job.Run(Ask(1)));
        Assert.Equal(4, Used());
        Assert.Single(Warnings("SUPER-D034"));
        // Windows can leave zeros at the end after a power failure.
        File.AppendAllText(file, new string('\0', 20000));
        Assert.Null(_job.Run(Ask(1)));
        Assert.Equal(5, Used());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"Calls\":2,\"Inp")]
    [InlineData("\0\0\0\n{}\n")]
    [InlineData(null)]
    public void AFileWithoutAnyTotalLeavesNothingOfTheBudget(string? text)
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"process":{"calls":100},"job":{"calls":100}}""";
        Assert.Null(_job.Run(Ask(2)));
        string file = Assert.Single(Directory.GetFiles(_job.Directory));
        // Longer than anything that Super reads.
        File.WriteAllText(file, text ?? new string('x', 3 * 1024 * 1024));
        for (int i = 0; i < 2; i++)
        {
            _job.Log.Clear();
            var step = Ask();
            // UiPath's own step still runs.
            var error = Assert.IsType<AiBudgetExceededException>(_job.Run(GenAi(), step));
            Assert.Equal(("process.calls", 100m, 100m, 0), (error.Budget, error.Limit, error.Used, step.Made));
            Assert.Contains("counts as used up", Assert.Single(Warnings("SUPER-D034")));
            Assert.Equal([("process.calls", true), ("job.calls", false)], _job.Usage.GetProperty("budgets").EnumerateArray()
                .Select(item => (item.GetProperty("name").GetString()!, item.GetProperty("usedUp").GetBoolean())).OrderDescending());
        }
        // The operator can start again.
        File.Delete(file);
        Assert.Null(_job.Run(Ask()));
        Assert.Equal(1, _job.Usage.GetProperty("budgets").EnumerateArray().Last().GetProperty("used").GetInt64());
    }

    [Fact]
    public void ALongTotalIsReadAsAWhole()
    {
        // Each unit code is in every line, and nothing limits their number.
        string units = string.Join(',', Enumerable.Range(0, 1500).Select(i => $"\"UNIT_{i:0000}\":0.25"));
        _job.Settings[GovernanceSettingKeys.AiCatalog] = """{"activities":{"TYPE":{"kind":"model","units":{UNITS}}}}"""
            .Replace("TYPE", typeof(AskModel).FullName).Replace("UNITS", units);
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"process":{"calls":3}}""";
        Assert.Null(_job.Run(Ask()));
        string file = Assert.Single(Directory.GetFiles(_job.Directory));
        Assert.InRange(new FileInfo(file).Length, 16 * 1024, 1024 * 1024);
        Assert.Null(_job.Run(Ask()));
        // A crash cut off a line that is just as long.
        File.AppendAllText(file, File.ReadAllLines(file)[^1][..^20]);
        var step = Ask(3);
        Assert.Equal(3, Assert.IsType<AiBudgetExceededException>(_job.Run(step)).Used);
        Assert.Equal(1, step.Made);
    }

    [Fact]
    public async Task JobsThatEndTogetherLoseNoCallAndANewDayStartsAtZero()
    {
        var run = new RunContext(Guid.NewGuid(), new RunMetadata(), ValueRedaction.Default);
        var day = new DateTime(2026, 12, 24, 23, 59, 59, DateTimeKind.Utc);
        static AiTotals One()
        {
            var one = new AiTotals();
            one.Add(1, 2, 3);
            return one;
        }
        // Each store opens the file itself, like another executor. Nothing in this process orders them.
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Factory.StartNew(() =>
        {
            for (int i = 0; i < 20;)
            {
                try { new ProcessUsage(_job.Directory, run).Add(One(), day, out bool _); i++; }
                catch (IOException) { /* Busy for longer than its patience. Nothing was added. */ }
            }
        }, TaskCreationOptions.LongRunning)));
        var store = new ProcessUsage(_job.Directory, run);
        Assert.Equal((120, 600), (store.Add(new(), day, out bool damaged).Calls, store.Add(new(), day, out bool _).Used("tokens")));
        Assert.False(damaged);
        Assert.Single(Directory.GetFiles(_job.Directory));

        Assert.Equal(1, store.Add(One(), day.AddSeconds(1), out bool _).Calls);
        Assert.Equal(2, Directory.GetFiles(_job.Directory).Length);
        store.Add(One(), day.AddDays(8), out bool _);
        Assert.Equal(2, Directory.GetFiles(_job.Directory).Length);
    }

    [Fact]
    public void AFileThatStaysBusyIsAFailureAndNotAnEmptyTotal()
    {
        var run = new RunContext(Guid.NewGuid(), new RunMetadata(), ValueRedaction.Default);
        var store = new ProcessUsage(_job.Directory, run);
        var one = new AiTotals();
        one.Add(1);
        store.Add(one, DateTime.UtcNow, out bool _);
        using var other = new FileStream(Assert.Single(Directory.GetFiles(_job.Directory)), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.ThrowsAny<IOException>(() => store.Add(one, DateTime.UtcNow, out bool _));
    }

    // With a job key this process still knows the totals. Without one only the saved text has them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASuspendedJobKeepsItsBudgetAndReportsItOnce(bool jobKey)
    {
        if (jobKey) _job.JobId = Guid.NewGuid();
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"job":{"calls":3},"process":{"calls":3}}""";
        var calls = new List<long>();
        // The first part makes two calls. The second one has one left, and the third one none.
        Assert.Null(await _job.RunParts(3, () => [Ask(2), new WaitForSignal(), Swallow(Ask(5)), GenAi(),
            new Observe(context => calls.Add(SuperExtensions.ReadAiUsage(context)!.Calls)), new WaitForSignal(), Swallow(Ask(5)), GenAi(),
            new Observe(context => calls.Add(SuperExtensions.ReadAiUsage(context)!.Calls))]));
        Assert.Equal([2, 1], calls);
        Assert.Equal(["job.calls", "process.calls"], _job.Budgets.Select(item => Attribute<string>(item, "budget_name")).Order());
        Assert.Equal(2, Warnings("SUPER-D032").Length);
        Assert.Equal([5m, 5m], _job.Usage.GetProperty("budgets").EnumerateArray().Select(item => item.GetProperty("used").GetDecimal()));
    }

    // A resumed workflow has no labels, and a project can change what redaction leaves of a name.
    [Fact]
    public async Task LabelsAndRedactionDoNotOpenAnotherTotal()
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"process":{"calls":3}}""";
        _job.Initialize = () => new() { FolderName = "Finance", TenantName = "Acme", OrganizationId = "org" };
        var steps = new List<AskModel>();
        AskModel Next(int times)
        {
            steps.Add(Ask(times));
            return steps[^1];
        }
        Assert.Null(await _job.RunParts(2, () => [Next(2), new WaitForSignal(), Swallow(Next(5))]));
        // The first part made two calls and the second one the last call.
        Assert.Equal((2, 1), (steps[0].Made, steps[^1].Made));

        _job.Initialize = () => new() { FolderName = "Sales" };
        _job.Settings[SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"names","patterns":["Invoice"]}""";
        var step = Ask();
        Assert.Equal("process.calls", Assert.IsType<AiBudgetExceededException>(_job.Run(step)).Budget);
        Assert.Equal(0, step.Made);
        Assert.Single(Directory.GetFiles(_job.Directory));
    }

    [Fact]
    public async Task ARefusalWithoutAnyCallIsNotReportedAgainAfterASuspension()
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"job":{"calls":0}}""";
        Assert.Null(await _job.RunParts(2, () => [Swallow(Ask()), new WaitForSignal(), Swallow(Ask())]));
        Assert.Single(_job.Budgets);
    }

    [Fact]
    public void ABudgetThatIsRenewedEveryDayIsReportedAgainOnAnotherDay()
    {
        var job = new JobUsage();
        Assert.True(job.Report("job.calls"));
        Assert.True(job.Report("process.calls 20261224"));
        var later = new JobUsage();
        later.Continue(job.Save());
        Assert.False(later.Report("job.calls"));
        Assert.False(later.Report("process.calls 20261224"));
        Assert.True(later.Report("process.calls 20261225"));
        // A name for each day of a long job would never leave the saved state.
        Assert.DoesNotContain("20261224", later.Save());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"Total":"{","Reported":[null]}""")]
    [InlineData("""{"Total":null,"Reported":null}""")]
    public void DamagedTotalsOfASuspendedJobCountAsNothing(string text)
    {
        var job = new JobUsage();
        job.Continue(text);
        Assert.Null(job.Save());
    }

    [Fact]
    public void AllRunsOfAJobShareItsBudget()
    {
        _job.JobId = Guid.NewGuid();
        _job.Machine[GovernanceSettingKeys.AiBudgetLimit] = """{"job":{"calls":2}}""";
        int made = 0;
        void Child()
        {
            using var run = _job.Code("Child");
            try
            {
                run.EnsureAiBudget();
                made++;
                run.TryRecordAiCall(AskModel.Call());
            }
            catch (AiBudgetExceededException) { }
            run.Complete();
        }

        using (var main = _job.Code("Main"))
        {
            for (int i = 0; i < 5; i++) Child();
            Assert.Throws<AiBudgetExceededException>(main.EnsureAiBudget);
            main.Complete();
        }
        // The job also goes on if no other run of it is open, and in a workflow.
        Child();
        Assert.IsType<AiBudgetExceededException>(_job.Run(Ask()));
        Assert.Equal(2, made);
        Assert.Equal("job.calls", Attribute<string>(Assert.Single(_job.Budgets), "budget_name"));

        _job.JobId = Guid.NewGuid();
        Child();
        Assert.Equal(3, made);
    }

    [Fact]
    public async Task RunsAtTheSameTimeLoseNoCall()
    {
        _job.JobId = Guid.NewGuid();
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"job":{"calls":1000}}""";
        var extension = _job.Extension(TimeSpan.FromMinutes(1));
        var host = _job.Host(); // Each call writes the project file.
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            using var run = CodedRun.Begin("Child", host, extensions: [extension]);
            for (int i = 0; i < 25; i++) run.TryRecordAiCall(AskModel.Call());
            run.Complete();
        })));
        Assert.Equal(200, JobUsage.For(_job.JobId.Value).Used("calls"));
    }

    [Fact]
    public async Task ACodedRunHasTheSameBudget()
    {
        _job.Settings[GovernanceSettingKeys.AiBudget] = """{"job":{"calls":1}}""";
        using var run = CodedRun.Begin("Main", extensions: [_job.Extension(), _job.Received]);
        await run.Step("First", () => { run.TryRecordAiCall(AskModel.Call()); return Task.CompletedTask; });
        Assert.Throws<AiBudgetExceededException>(run.EnsureAiBudget);
        run.Complete();
        Assert.Equal("refused", Attribute<string>(Assert.Single(_job.Budgets), "budget_action"));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("{}", true)]
    [InlineData("""{"job":{"calls":1,"tokens":2.5,"units":{"AIU":1,"PLTU":0.2},"cost":{"USD":1}},"process":{"calls":0}}""", true)]
    [InlineData("[]", false)]
    [InlineData("""{"day":{"calls":1}}""", false)]
    [InlineData("""{"job":{"call":1}}""", false)]
    [InlineData("""{"job":{"calls":"1"}}""", false)]
    [InlineData("""{"job":{"calls":-1}}""", false)]
    [InlineData("""{"job":{"units":{"A B":1}}}""", false)]
    [InlineData("""{"job":{"units":1}}""", false)]
    [InlineData("""{"job":1}""", false)]
    public void TheParserAndThePublishedSchemaAgreeOnBudgets(string? text, bool valid)
    {
        Assert.Equal(valid, Record.Exception(() => AiBudgets.Parse(text)) is null);
        if (text != null) Assert.Equal(valid, JsonSchemaValidator.Validate(text, AiUsageData.Read("budget.schema.json")).Length == 0);
    }
}
