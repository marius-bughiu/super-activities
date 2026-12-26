using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Activities.XamlIntegration;
using System.Diagnostics;
using System.Text.Json;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;
using static Super.AppInsights.Activities.Tests.TransactionJob;
using Activity = System.Activities.Activity;
using Names = Super.Extensions.TelemetryConventions;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.AppInsights.Activities.Tests;

/// <summary>Jobs as Application Insights receives them: one request with its dependencies, exceptions and events.</summary>
public sealed class TransactionTests
{
    private const string Trace = "0af7651916cd43dd8448eb211c80319c", Span = "b7ad6b7169203331";

    private static Received Request(IEnumerable<Received> items) => Assert.Single(items, static item => item.Kind == "RequestData");
    private static Received[] Dependencies(IEnumerable<Received> items) => items.Where(static item => item.Kind == "RemoteDependencyData").ToArray();
    private static Received[] Exceptions(IEnumerable<Received> items) => items.Where(static item => item.Kind == "ExceptionData").ToArray();
    private static Received[] Events(IEnumerable<Received> items) => items.Where(static item => item.Kind == "EventData").ToArray();

    private static Activity Fault(string text = "Synthetic failure") =>
        new Throw { DisplayName = "Call the service", Exception = new InArgument<Exception>(_ => new InvalidOperationException(text)) };

    private static TryCatch Handled(Activity attempt) => new()
    {
        DisplayName = "Try",
        Try = attempt,
        Catches = { new Catch<InvalidOperationException> { Action = new() { Handler = Work("Recover") } } },
    };

    [Fact]
    public async Task EveryActivityIsADependencyBelowTheActivityThatScheduledIt()
    {
        var job = new TransactionJob();
        var raw = new RawRecords();
        var items = await job.Run(Workflow(
            new TrackEvent { EventName = "OrderPlaced" },
            new Parallel
            {
                DisplayName = "Load",
                Branches = { Work("Customer"), new Sequence { DisplayName = "Lines", Activities = { Work("First"), Work("Second") } } },
            },
            Work("Save")), raw);

        var request = Request(items);
        Assert.Equal(ProcessName, request.Name);
        Assert.True(request.Success);
        Assert.Null(request.Parent);
        Assert.Equal("Closed", request.Data.GetProperty("responseCode").GetString());
        Assert.Equal("Closed", request[Names.RunOutcome]);
        Assert.Equal(job.Id.ToString("D"), request[Names.JobKey]);
        Assert.Equal("Main.xaml", request[Names.WorkflowFile]);

        // The runtime's own records say who scheduled whom.
        var dependencies = Dependencies(items);
        var ids = dependencies.ToDictionary(item => item[Names.ActivityInstanceId]!, item => item.Id);
        Assert.Equal(raw.Parents.Keys.Order(), ids.Keys.Order());
        Assert.All(dependencies, item =>
        {
            var parent = raw.Parents[item[Names.ActivityInstanceId]!];
            Assert.Equal(parent == null ? request.Id : ids[parent], item.Parent);
            Assert.Equal("InProc", item.Data.GetProperty("type").GetString());
            Assert.True(item.Success);
            Assert.True(item.Time >= request.Time && item.Time + item.Duration <= request.Time + request.Duration);
            Assert.Equal(job.Id.ToString("D"), item[Names.JobKey]);
        });
        Assert.Equal(new[] { "Customer", "First", "Lines", "Load", "Main", "Save", "Second", "Super Initialize", "Track Event" },
            dependencies.Select(item => item.Name).Order());

        // Everything belongs to one transaction and one process.
        var placed = Assert.Single(Events(items));
        Assert.Equal("OrderPlaced", placed.Name);
        Assert.Equal(request.Id, placed.Parent);
        Assert.Empty(Exceptions(items));
        Assert.All(items, item =>
        {
            Assert.Equal(job.Id.ToString("N"), item.Operation);
            Assert.Equal(ProcessName, item.OperationName);
            Assert.Equal((ProcessName, Environment.MachineName, "1.2.3"), item.Role);
            TelemetryConventionTests.AssertDeclared(item.Kind == "EventData" ? [] :
                item.Data.GetProperty("properties").EnumerateObject().Select(property => property.Name));
        });
        Assert.Empty(job.Robot.Problems);
    }

    // docs/security/M.Super.AppInsights.Activities.md lists all data that leaves the Robot. If this fails after an
    // upgrade of the SDK or a new dimension, update that page.
    [Fact]
    public async Task TheEnvelopesHoldOnlyTheFieldsOnTheSecurityPage()
    {
        var job = new TransactionJob { Settings = { [AppInsightsSettingKeys.LegacyEvents] = true, [AppInsightsSettingKeys.CaptureArguments] = true } };
        var item = new Dictionary<string, object> { [TraceContext.TraceParentKey] = $"00-{Trace}-{Span}-01" };
        var queued = new Sequence
        {
            DisplayName = "Process invoice",
            Activities =
            {
                new LinkTraceFromItem
                {
                    SpecificContent = new InArgument<Dictionary<string, object>>(_ => item), QueueName = "Invoices", ItemId = "42",
                },
                Handled(Fault()),
            },
        };
        var root = Workflow(new TrackEvent { EventName = "OrderPlaced" }, queued, Work("Save"));
        var start = (SuperInitialize)root.Activities[0];
        start.FolderName = "Finance";
        start.RobotName = "Robot 7";
        start.TenantName = "Test";
        start.OrganizationId = "acme";
        var items = await job.Run(root);
        Assert.Contains(items, sent => sent[Names.QueueName] == "Invoices" && sent[Names.MessagingMessageId] == "42" && sent["_MS.links"] != null);

        var columns = new Dictionary<string, string>
        {
            ["RequestData"] = "duration id name responseCode success ver",
            ["RemoteDependencyData"] = "duration id name resultCode success type ver",
            ["ExceptionData"] = "exceptions/hasFullStack exceptions/message exceptions/typeName ver",
            ["EventData"] = "name ver",
        };
        Assert.Equal(columns.Keys.Order(), items.Select(item => item.Kind).Distinct().Order());
        foreach (var sent in items)
        {
            using var json = JsonDocument.Parse(sent.Raw);
            var fields = Fields(json.RootElement).Distinct().Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(["data/baseType", "iKey", "name", "time"], fields.Where(field =>
                !field.StartsWith("tags/", StringComparison.Ordinal) && !field.StartsWith("data/baseData/", StringComparison.Ordinal)));
            const string data = "data/baseData/", properties = data + "properties/";
            Assert.Equal(columns[sent.Kind].Split(' '), fields.Where(field => field.StartsWith(data, StringComparison.Ordinal) &&
                !field.StartsWith(properties, StringComparison.Ordinal)).Select(field => field[data.Length..]));
            OnTheSecurityPage(fields.Where(field => field.StartsWith("tags/", StringComparison.Ordinal)).Select(field => field["tags/".Length..])
                .Concat(fields.Where(field => field.StartsWith(properties, StringComparison.Ordinal)).Select(field => field[properties.Length..])));
        }
    }

    [Fact]
    public void ASignedPolicyAddsOnlyFieldsOnTheSecurityPage()
    {
        var run = new RunContext(Guid.NewGuid(), new RunMetadata { Policy = new("central", 17, new string('a', 64)) }, ValueRedaction.Default);
        var now = DateTime.UtcNow;
        var span = new SpanRecord(run, Span, run.Trace.SpanId, "Save", now, now) { Attributes = [new(Names.ActivityStarted, false)] };
        var names = SpanActivity.Convert(span, new AppInsightsSettings(), CloudRole.Of(run), out _).TagObjects.Select(tag => tag.Key)
            .Where(name => name.StartsWith(TelemetrySchema.Prefix, StringComparison.Ordinal)).ToArray();
        Assert.Superset(new HashSet<string> { Names.PolicyId, Names.PolicyVersion, Names.PolicySha256, Names.ActivityStarted }, names.ToHashSet());
        OnTheSecurityPage(names);
    }

    private static void OnTheSecurityPage(IEnumerable<string> names)
    {
        var page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "security-page.md"));
        foreach (var name in names)
            Assert.Contains("`" + name.Replace(Names.ArgumentPrefix + "Message", "activity.argument.<name>").Replace("Arg.Message", "Arg.<name>")
                .Replace(TelemetrySchema.Prefix, "") + "`", page);
    }

    private static IEnumerable<string> Fields(JsonElement element, string path = "") => element.ValueKind switch
    {
        JsonValueKind.Null => [],
        JsonValueKind.Array => element.EnumerateArray().SelectMany(item => Fields(item, path)),
        JsonValueKind.Object => element.EnumerateObject().SelectMany(property =>
            Fields(property.Value, path.Length == 0 ? property.Name : path + "/" + property.Name)),
        _ => [path],
    };

    [Fact]
    public async Task AFaultCaughtByTryCatchIsAHandledExceptionInASuccessfulRequest()
    {
        var job = new TransactionJob();
        var items = await job.Run(Workflow(Handled(Fault("Order 42 at /private/orders"))));

        Assert.Null(job.Error);
        Assert.True(Request(items).Success);
        var source = Assert.Single(Dependencies(items), item => !item.Success);
        Assert.Equal("Call the service", source.Name);
        Assert.Equal("Faulted", source.Data.GetProperty("resultCode").GetString());
        var exception = Assert.Single(Exceptions(items));
        Assert.Equal(source.Id, exception.Parent);
        Assert.Equal(Request(items).Operation, exception.Operation);
        Assert.Equal("true", exception[Names.FaultHandled]);
        Assert.Equal("System", exception[Names.FaultKind]);
        Assert.Equal("Main.xaml", exception[Names.WorkflowFile]);
        Assert.Equal("Call the service", exception[Names.ActivityDisplayName]);
        Assert.Equal(source[Names.ActivityInstanceId], exception[Names.ActivityInstanceId]);
        Assert.Equal(source.Role, exception.Role);
        // The exporter does not copy the name to an exception. Update the guide if it starts to.
        Assert.Equal((ProcessName, (string?)null), (source.OperationName, exception.OperationName));
        var details = Assert.Single(exception.Data.GetProperty("exceptions").EnumerateArray());
        Assert.Equal(typeof(InvalidOperationException).FullName, details.GetProperty("typeName").GetString());
        Assert.Equal(SpanActivity.NoMessage, details.GetProperty("message").GetString());
        Assert.False(details.TryGetProperty("stack", out var stack) && stack.GetString() != null);
        Assert.All(items, item => Assert.DoesNotContain("Order 42", item.Raw));
        Assert.All(items, item => Assert.DoesNotContain("/projects/orders", item.Raw));
    }

    [Fact]
    public async Task AnUnhandledFaultFailsTheRequestAndItsContainersWithOneException()
    {
        var job = new TransactionJob();
        var items = await job.Run(Workflow(new Sequence { DisplayName = "Order", Activities = { Fault() } }));

        Assert.IsType<InvalidOperationException>(job.Error);
        var request = Request(items);
        Assert.False(request.Success);
        Assert.Equal(typeof(InvalidOperationException).FullName, request[Names.ErrorType]);
        Assert.Equal(request[Names.RunOutcome], request.Data.GetProperty("responseCode").GetString());
        Assert.Equal(new[] { "Call the service", "Main", "Order" },
            Dependencies(items).Where(item => !item.Success).Select(item => item.Name).Order());
        var exception = Assert.Single(Exceptions(items));
        Assert.Equal("false", exception[Names.FaultHandled]);
        // SuperFailedJobs.kql finds the exception that ended the job by this type.
        Assert.Equal(request[Names.ErrorType], Assert.Single(exception.Data.GetProperty("exceptions").EnumerateArray()).GetProperty("typeName").GetString());
        Assert.Equal(Dependencies(items).Single(item => item.Name == "Call the service").Id, exception.Parent);
    }

    [Fact]
    public async Task ACanceledStepIsNoFailure()
    {
        var items = await new TransactionJob().Run(Workflow(new Parallel
        {
            CompletionCondition = new System.Activities.Expressions.Literal<bool>(true),
            Branches = { new WaitForSignal { DisplayName = "Wait" }, Work("First") },
        }));
        Assert.True(Request(items).Success);
        var canceled = Assert.Single(Dependencies(items), item => item[Names.ActivityState] == ActivityStates.Canceled);
        Assert.True(canceled.Success);
        Assert.Equal("Canceled", canceled.Data.GetProperty("resultCode").GetString());
        Assert.Empty(Exceptions(items));
    }

    // The fields of the first query in README.md. Its table is customEvents.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LegacyEventsKeepTheReadmeQueryWorking(bool legacy)
    {
        var job = new TransactionJob();
        if (legacy) job.Settings[AppInsightsSettingKeys.LegacyEvents] = "True";
        var items = await job.Run(Workflow(Work("Save")));

        var rows = Events(items).Where(item => item.Name == "Activity").ToArray();
        Assert.Equal(legacy ? new[] { "Main", "Save", "Super Initialize" } : [], rows.Select(row => row["ActivityName"]).Order());
        var dependencies = Dependencies(items).ToDictionary(item => item[Names.ActivityInstanceId]!);
        Assert.Equal(3, dependencies.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal("Closed", row["State"]);
            Assert.True(Guid.TryParse(row["WorkflowInstanceId"], out _));
            Assert.Equal(Request(items).Operation, row.Operation);
            Assert.Equal(Request(items).Role, row.Role);
            // Both describe the same completion. The event has the time of the end, the dependency that of the start.
            var dependency = dependencies[row["ActivityInstanceId"]!];
            Assert.Equal(dependency.Time + dependency.Duration, row.Time, TimeSpan.FromMilliseconds(1));
        });
        Assert.Empty(job.Robot.Problems);
    }

    [Fact]
    public async Task ACallersTraceContinuesInTheRequest()
    {
        var job = new TransactionJob();
        var root = Workflow(new TrackEvent { EventName = "OrderPlaced" });
        ((SuperInitialize)root.Activities[0]).TraceParent = $"00-{Trace}-{Span}-01";
        var items = await job.Run(root);

        Assert.All(items, item => Assert.Equal(Trace, item.Operation));
        Assert.Equal(Span, Request(items).Parent);
        Assert.Equal(Request(items).Id, Assert.Single(Events(items)).Parent);
        Assert.Equal(job.Id.ToString("D"), Request(items)[Names.JobKey]);
    }

    // The caller turned the trace off. What a workflow sends on purpose is not part of that decision.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithAnUnsampledCallerOnlyCustomEventsLeave(bool versioned)
    {
        var job = new TransactionJob();
        job.Settings[AppInsightsSettingKeys.LegacyEvents] = true;
        job.Settings[AppInsightsSettingKeys.UseVersionedDimensions] = versioned;
        var root = Workflow(new TrackEvent { EventName = "OrderPlaced" }, Handled(Fault()));
        ((SuperInitialize)root.Activities[0]).TraceParent = $"00-{Trace}-{Span}-00";
        var items = await job.Run(root);

        Assert.All(items, item => Assert.Equal("EventData", item.Kind));
        Assert.Single(items, item => item.Name == "OrderPlaced");
        Assert.Contains(items, item => item.Name == "Activity");
        Assert.All(items, item => Assert.Equal((Trace, Span), (item.Operation, item.Parent)));
        // Without a request only this key tells SuperJobTimeline.kql which job sent them.
        Assert.All(items, item => Assert.Equal(versioned ? job.Id.ToString("D") : null, item[Names.JobKey]));
        Assert.Contains(job.Robot.Log, entry => entry.Message.Contains("does not record this trace"));
        Assert.Empty(job.Robot.Problems);
    }

    [Fact]
    public async Task RulesHideActivitiesAndTheirNamesFromEveryItem()
    {
        var job = new TransactionJob();
        job.Settings[SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"Try","level":"Off"}]""";
        job.Settings[SuperExtensionsSettingKeys.SensitiveNames] = "secret";
        job.Settings[SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"orders","mode":"mask","patterns":["REF-[0-9]+"]}""";
        var step = Work("Order REF-123");
        var items = await job.Run(Workflow(Handled(Fault("REF-456")), step));

        Assert.All(items, item => Assert.DoesNotContain("REF-", item.Raw));
        Assert.DoesNotContain(Dependencies(items), item => item.Name == "Try");
        // The children of a hidden activity move up to the next visible one.
        var main = Assert.Single(Dependencies(items), item => item.Name == "Main");
        Assert.Equal(main.Id, Assert.Single(Dependencies(items), item => item.Name == "Call the service").Parent);
        Assert.Contains(Dependencies(items), item => item.Name == "Order [redacted]");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ArgumentsAndMessagesNeedTheirOwnSettings(bool capture)
    {
        var job = new TransactionJob();
        job.Settings[AppInsightsSettingKeys.CaptureArguments] = capture;
        job.Settings[AppInsightsSettingKeys.CaptureExceptionMessages] = capture;
        var items = await job.Run(Workflow(new WriteMessage { DisplayName = "Save", Message = "Order 42" },
            Handled(Fault("Order 42 failed. Card 4111 1111 1111 1111"))));

        var message = Assert.Single(Exceptions(items)).Data.GetProperty("exceptions")[0].GetProperty("message").GetString()!;
        Assert.Equal(capture, message.Contains("Order 42 failed"));
        Assert.Equal(capture ? "Order 42" : null,
            Assert.Single(Dependencies(items), item => item.Name == "Save")[Names.ArgumentPrefix + "Message"]);
        Assert.All(items, item => Assert.DoesNotContain("4111 1111 1111 1111", item.Raw));
        Assert.Equal(capture, items.Any(item => item.Raw.Contains("Order 42")));
    }

    [Theory]
    [InlineData(AppInsightsSettingKeys.Enabled, "false")]
    [InlineData(SuperExtensionsSettingKeys.AllowedExtensionTypes, "Other.Extension")]
    public async Task ADisabledExtensionSendsNothing(string setting, string value)
    {
        var job = new TransactionJob();
        job.Settings[setting] = value;
        Assert.Empty(await job.Run(Workflow(Handled(Fault()))));
        Assert.Empty(job.Robot.Problems);
    }

    [Fact]
    public async Task ARejectedBatchIsReportedAndDoesNotFailTheJob()
    {
        var job = new TransactionJob(reject: true);
        await job.Run(Workflow(Work("Save")));
        Assert.Null(job.Error);
        Assert.Single(job.Robot.Problems, entry => entry.Message.Contains("HTTP 403"));
    }

    [Fact]
    public async Task WithoutAdditionalEventsTheJobKeepsItsRequestAndWarnsOnce()
    {
        var job = new TransactionJob();
        var items = await job.Run(new Sequence { DisplayName = "Main", Activities = { new SuperInitialize(), Handled(Fault()) } });
        Assert.True(Request(items).Success);
        Assert.NotEmpty(Dependencies(items));
        Assert.Empty(Exceptions(items));
        Assert.Single(job.Robot.Log, entry => entry.EventType == TraceEventType.Warning &&
            entry.Message.Contains("Select these additional events on Super Initialize."));
    }

    [Fact]
    public async Task TheSampleProjectIsOneTransactionWithTheTreeInItsReadme()
    {
        var workflow = (DynamicActivity)ActivityXamlServices.Load(Path.Combine(AppContext.BaseDirectory, "Sample", "Main.xaml"));
        var load = workflow.Implementation;
        workflow.Implementation = () =>
        {
            var root = load();
            var attempt = (TryCatch)((Parallel)((Sequence)root).Activities[1]).Branches[1];
            // The exception of the sample, without the Visual Basic compiler.
            ((Throw)attempt.Try).Exception = new InArgument<Exception>(_ => new TimeoutException("Synthetic timeout"));
            return root;
        };
        workflow.DisplayName = "Main";
        var job = new TransactionJob();
        job.Settings.Remove(SuperExtensionsSettingKeys.VolumePolicy);
        var items = await job.Run(workflow);

        var names = Dependencies(items).ToDictionary(item => item.Id, item => item.Name);
        names.Add(Request(items).Id, "Process name");
        var actual = Dependencies(items).Append(Request(items)).Select(item =>
            (item.Parent == null ? "" : names[item.Parent], names[item.Id], !item.Success)).Order();
        Assert.Equal(Tree(Path.Combine(AppContext.BaseDirectory, "Sample", "README.md")).Order(), actual);
        Assert.Equal("true", Assert.Single(Exceptions(items))[Names.FaultHandled]);
    }

    private static IEnumerable<(string Parent, string Name, bool Failed)> Tree(string readme)
    {
        const string error = " (Error)";
        var path = new List<string>();
        foreach (var line in File.ReadAllText(readme).ReplaceLineEndings("\n").Split("```text\n")[1].Split("\n```")[0].Split('\n'))
        {
            var name = line.TrimStart();
            int depth = (line.Length - name.Length) / 2;
            path.RemoveRange(depth, path.Count - depth);
            path.Add(name.Replace(error, ""));
            yield return (depth == 0 ? "" : path[depth - 1], path[depth], name.EndsWith(error, StringComparison.Ordinal));
        }
    }

    private sealed class RawRecords : TrackingParticipant
    {
        internal Dictionary<string, string?> Parents { get; } = [];

        public RawRecords() => TrackingProfile = new TrackingProfile
        {
            ImplementationVisibility = ImplementationVisibility.All,
            Queries = { new ActivityScheduledQuery() },
        };

        protected override void Track(TrackingRecord record, TimeSpan timeout)
        {
            if (record is ActivityScheduledRecord scheduled) Parents.Add(scheduled.Child.InstanceId, scheduled.Activity?.InstanceId);
        }
    }
}
