using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.Statements;
using System.Activities.ViewModels;
using System.Activities.XamlIntegration;
using System.Globalization;
using Super.Extensions;
using Super.OpenTelemetry.Activities;
using Super.OpenTelemetry.Activities.ViewModels;
using Xunit;
using static Super.AppInsights.Activities.Tests.TransactionJob;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.AppInsights.Activities.Tests;

/// <summary>Start Span and its companions with Application Insights as the only destination, and in the designer.</summary>
public sealed class CustomSpanTests
{
    private static Received One(IEnumerable<Received> items, string kind, string name) =>
        Assert.Single(items, item => item.Kind == kind && item.Name == name);
    private static Received[] Exceptions(IEnumerable<Received> items) => items.Where(static item => item.Kind == "ExceptionData").ToArray();

    private static StartSpan Span(string name, params Activity[] steps)
    {
        var span = new StartSpan { Name = name };
        foreach (var step in steps) span.Activities.Add(step);
        return span;
    }

    private static Dictionary<string, InArgument> Row<T>(string name, T value) => new() { [name] = new InArgument<T>((ActivityContext _) => value) };

    private static TryCatch Record(Exception error, bool failed, string name) => new()
    {
        DisplayName = "Try " + name,
        Try = new Throw { DisplayName = name, Exception = new InArgument<Exception>(_ => error) },
        Catches =
        {
            new Catch<Exception>
            {
                Action = new()
                {
                    Argument = new("error"),
                    Handler = new RecordException { Exception = new InArgument<Exception>(_ => error), SetErrorStatus = failed },
                }
            }
        },
    };

    [Fact]
    public async Task ASpanIsADependencyWithItsAttributesEventsAndExceptions()
    {
        var job = new TransactionJob();
        // A number must not depend on the language of the Robot.
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var span = Span("Process invoice", Work("Save"),
                new AddSpanAttributes { Attributes = Row("invoice.amount", 129.95m) },
                new AddSpanEvent { EventName = "Approved", Attributes = Row("approval.hours", 1.5) },
                Record(new InvalidOperationException("Synthetic text"), failed: true, "Call the service"));
            // This name would change how the exporter counts.
            span.Attributes = new();
            span.Attributes["microsoft.sample_rate"] = new InArgument<int>(1);
            span.Kind = SpanKind.Client;
            var items = await job.Run(Workflow(span, new AddSpanEvent { EventName = "Done", Attributes = Row("invoices", 1) }));

            var request = Assert.Single(items, static item => item.Kind == "RequestData");
            Assert.True(request.Success);
            var dependency = One(items, "RemoteDependencyData", "Process invoice");
            Assert.False(dependency.Success);
            Assert.Equal("InProc", dependency.Data.GetProperty("type").GetString());
            Assert.Equal(("129.95", "1"), (dependency["invoice.amount"], dependency["super.property.microsoft.sample_rate"]));
            Assert.Equal(dependency.Id, One(items, "RemoteDependencyData", "Save").Parent);
            Assert.DoesNotContain(items, static item => item.Kind == "RemoteDependencyData" && item.Name is "Add Span Attributes" or "Add Span Event" or "Record Exception");

            var approved = One(items, "EventData", "Approved");
            Assert.Equal(("1.5", TelemetrySchema.Version, job.Id.ToString("D")), (approved["approval.hours"], approved[Names.SchemaVersion], approved[Names.JobKey]));
            Assert.Equal(dependency.Id, approved.Parent);
            Assert.Equal(("1", request.Id), (One(items, "EventData", "Done")["invoices"], One(items, "EventData", "Done").Parent));
            Assert.All(items, item => Assert.Equal((job.Id.ToString("N"), request.Role), (item.Operation, item.Role)));

            // One from the activity that raised it, which knows that a handler took it, and one from Record Exception.
            var exceptions = Exceptions(items);
            Assert.Equal(2, exceptions.Length);
            Assert.Equal(["true"], exceptions.Where(item => item.Parent == One(items, "RemoteDependencyData", "Call the service").Id).Select(item => item[Names.FaultHandled]));
            Assert.Equal([null], exceptions.Where(item => item.Parent == dependency.Id).Select(item => item[Names.FaultHandled]));
            Assert.All(exceptions, static item =>
            {
                Assert.Contains("System.InvalidOperationException", item.Raw);
                Assert.DoesNotContain("Synthetic text", item.Raw);
            });
            Assert.Empty(job.Robot.Problems);
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public async Task ConventionNamesStayAttributesAndChangeNoColumn()
    {
        string[] names = ["az.namespace", "client.address", "db.system", "db.system.name", "db.query.text", "gen_ai.operation.name", "gen_ai.conversation.id", "http.request.method",
            "http.response.status_code", "messaging.system", "messaging.destination.name", "net.peer.name", "network.protocol.name", "peer.service", "rpc.system", "server.address", "url.full"];
        Dictionary<string, InArgument> Rows() => names.ToDictionary(static name => name, static _ => (InArgument)new InArgument<string>("https://suppliers.example/v1"));
        var span = Span("Look up supplier");
        span.Attributes = Rows();
        var items = await new TransactionJob().Run(Workflow(span, new AddSpanAttributes { Attributes = Rows(), Target = SpanTarget.Root },
            new AddSpanEvent { EventName = "Asked", Attributes = Rows() }));

        var dependency = One(items, "RemoteDependencyData", "Look up supplier");
        Assert.Equal(("InProc", "Closed"), (dependency.Data.GetProperty("type").GetString(), dependency.Data.GetProperty("resultCode").GetString()));
        Assert.False(dependency.Data.TryGetProperty("target", out _));
        foreach (var item in new[] { dependency, One(items, "RequestData", ProcessName) })
            Assert.All(names, name => Assert.Equal("https://suppliers.example/v1", item["super.property." + name]));
        Assert.All(names, name => Assert.Equal("https://suppliers.example/v1", One(items, "EventData", "Asked")[name]));
    }

    // Link Trace From Item adds its own fields to the span around it.
    [Fact]
    public async Task TheAttributesOfAQueueConsumerChangeNoColumnEither()
    {
        string[] names = ["messaging.system", "messaging.url", "messaging.batch.message_count"];
        var item = new Dictionary<string, object> { [TraceContext.TraceParentKey] = "00-11111111111111111111111111111111-2222222222222222-01" };
        var span = Span("Process invoice", new LinkTraceFromItem
        {
            SpecificContent = new InArgument<Dictionary<string, object>>(_ => item),
            QueueName = "Invoices", ItemId = "42",
        });
        span.Attributes = names.Append(Names.MessagingSystemName).ToDictionary(static name => name, static _ => (InArgument)new InArgument<string>("own"));
        var dependency = One(await new TransactionJob().Run(Workflow(span)), "RemoteDependencyData", "Process invoice");
        Assert.Equal(("InProc", "Closed"), (dependency.Data.GetProperty("type").GetString(), dependency.Data.GetProperty("resultCode").GetString()));
        Assert.All(names, name => Assert.Equal("own", dependency["super.property." + name]));
        Assert.Equal(("uipath_orchestrator", "Invoices", "42"),
            (dependency[Names.MessagingSystemName], dependency[Names.QueueName], dependency[Names.MessagingMessageId]));
    }

    [Fact]
    public async Task TheMessageOfARecordedExceptionNeedsTheOptionOfThisDestination()
    {
        var job = new TransactionJob { Settings = { [AppInsightsSettingKeys.CaptureExceptionMessages] = true } };
        var items = await job.Run(Workflow(Span("Work", Record(new InvalidOperationException("Card 4111111111111111 declined"), failed: false, "Pay"))));
        Assert.True(One(items, "RemoteDependencyData", "Work").Success);
        var recorded = Assert.Single(Exceptions(items), item => item.Parent == One(items, "RemoteDependencyData", "Work").Id);
        Assert.Contains("Card 411111******1111 declined", recorded.Raw);
        Assert.DoesNotContain("4111111111111111", string.Concat(items.Select(static item => item.Raw)));
        Assert.DoesNotContain("   at ", recorded.Raw);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStartSpanAloneTurnsFaultsIntoExceptions(bool custom)
    {
        var job = new TransactionJob();
        var workflow = Workflow(
            new TryCatch
            {
                Try = new Throw { DisplayName = "Call the service", Exception = new InArgument<Exception>(_ => new InvalidOperationException()) },
                Catches = { new Catch<Exception>() },
            },
            custom ? Span("Unrelated") : Work("Unrelated"));
        // No selection under Additional events.
        workflow.Activities[0] = new SuperInitialize();
        var items = await job.Run(workflow);
        var failed = One(items, "RemoteDependencyData", "Call the service");
        Assert.Equal(custom ? [failed.Id] : [], Exceptions(items).Select(static item => item.Parent));
        Assert.Equal(custom ? 0 : 1, job.Robot.Log.Count(static entry => entry.Message.Contains("SUPER-D010")));
    }

    [Fact]
    public void EveryEventArrivesEvenIfABatchHasMoreThanTheQueueOfTheSdk()
    {
        const int spans = 500, events = 9;
        // The endpoint is slower than the workflow, so the SDK's own thread cannot make room in time.
        using var receiver = new TestIngestion { Delay = TimeSpan.FromMilliseconds(50) };
        using var sender = new AzureMonitorEventSink($"InstrumentationKey={Guid.NewGuid()}", null, null, receiver.Transport);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings { FlushTimeoutSeconds = 30 }, sender);
        var number = new DelegateInArgument<int>("number");
        var span = Span("Process invoice");
        for (int i = 0; i < events; i++)
        {
            int index = i;
            span.Activities.Add(new AddSpanEvent { EventName = "Checked", Attributes = new() { ["check"] = new InArgument<string>(context => $"{number.Get(context)}.{index}") } });
        }
        var root = new ForEach<int> { Values = new InArgument<IEnumerable<int>>(_ => Enumerable.Range(0, spans)), Body = new() { Argument = number, Handler = span } };
        new System.Activities.WorkflowInvoker(root).UseSuperExtensions(root, [extension], projectSettings: new Settings(new())).Invoke(WorkflowTestHost.Timeout);

        var items = receiver.Events.Select(static item => Received.Parse(item.GetRawText())).ToArray();
        // A build once received one span less. If that happens again, show what arrived in its place.
        string arrived = string.Join(", ", receiver.Events.Select(static item => item.GetProperty("data"))
            .GroupBy(static data => $"{data.GetProperty("baseType")} {(data.GetProperty("baseData").TryGetProperty("name", out var name) ? name : "(no name)")}")
            .Select(static group => $"{group.Count()} {group.Key}").Append($"{extension.DroppedEventCount} dropped"));
        Assert.True(items.Count(static item => item.Kind == "RemoteDependencyData" && item.Name == "Process invoice") == spans, arrived);
        Assert.True(items.Where(static item => item.Kind == "EventData").Select(static item => item["check"]).Distinct().Count() == spans * events, arrived);
        Assert.True(items.Count(static item => item.Kind == "EventData") == spans * events, arrived);
    }

    [Fact]
    public void AFailedPartOfALargeBatchFailsTheFlush()
    {
        using var receiver = new TestIngestion { Status = System.Net.HttpStatusCode.Forbidden };
        using var sender = new AzureMonitorEventSink($"InstrumentationKey={Guid.NewGuid()}", null, null, receiver.Transport);
        void Send(int count) { for (int i = 0; i < count; i++) sender.TrackEvent("Checked", new Dictionary<string, string>()); }
        // The part that did not fit is sent with the next event, before anybody asks for the result.
        Send(2049);
        receiver.Status = System.Net.HttpStatusCode.OK;
        Assert.Equal(403, Assert.Throws<IngestionException>(sender.Flush).Status);
        Send(1);
        sender.Flush();
        Assert.Equal(2050, receiver.Events.Count);
    }

    [Fact]
    public async Task TheSampleWorksWithApplicationInsightsAlone()
    {
        var workflow = ActivityXamlServices.Load(Path.Combine(AppContext.BaseDirectory, "CustomSpans", "Main.xaml"),
            new ActivityXamlServicesSettings { CompileExpressions = true });
        var job = new TransactionJob();
        // The default selection.
        job.Settings.Remove(SuperExtensionsSettingKeys.VolumePolicy);
        var items = await job.Run(workflow);
        Assert.Null(job.Error);
        var lookup = One(items, "RemoteDependencyData", "Look up supplier");
        Assert.False(lookup.Success);
        Assert.Equal(One(items, "RemoteDependencyData", "Process invoice").Id, lookup.Parent);
        Assert.Equal((lookup.Id, "3"), (One(items, "EventData", "Local list used").Parent, One(items, "EventData", "Local list used")["supplier.list.age_days"]));
        Assert.Equal(2, Exceptions(items).Length);
        Assert.Equal("1", Assert.Single(items, static item => item.Kind == "RequestData")["invoices.processed"]);
    }

    [Theory]
    [InlineData(typeof(StartSpan), typeof(StartSpanViewModel), "Name", "Attributes", "Activities")]
    [InlineData(typeof(AddSpanAttributes), typeof(AddSpanAttributesViewModel), "Attributes", "Target")]
    [InlineData(typeof(AddSpanEvent), typeof(AddSpanEventViewModel), "EventName", "Attributes")]
    [InlineData(typeof(RecordException), typeof(RecordExceptionViewModel), "Exception", "SetErrorStatus")]
    [InlineData(typeof(RecordMetric), typeof(RecordMetricViewModel), "MetricName", "Value", "Instrument", "Attributes")]
    [InlineData(typeof(IncrementCounter), typeof(IncrementCounterViewModel), "CounterName", "Increment", "Attributes")]
    public async Task TheDesignerShowsWhatTheActivityNeeds(Type activity, Type designer, params string[] card)
    {
        var entry = Assert.Single(ActivityMetadata.Read(activity.Assembly), entry => entry.FullName == activity.FullName);
        using var model = entry.CreateDesigner(activity.Assembly);
        Assert.IsType(designer, model);
        await model.InitializeAsync([]);
        var properties = (await model.GetBrowsablePropertiesAsync()).Where(static property => property.Name != "DisplayName").OrderBy(static property => property.OrderIndex).ToArray();
        Assert.Equal(card, properties.Where(static property => property.IsPrincipal).Select(static property => property.Name));
        Assert.Equal(activity == typeof(RecordMetric) ? card[..2] : card[..1], properties.Where(static property => property.IsRequired).Select(static property => property.Name));
        foreach (var property in properties)
        {
            if (property.Name == "Attributes") Assert.Equal(ViewModelWidgetType.Dictionary, property.Widget.Type);
            if (property.Name == "Activities") Assert.Equal(ViewModelWidgetType.Container, property.Widget.Type);
            if (property.Name is "Kind" or "Target" or "Instrument") Assert.Equal(ViewModelWidgetType.Dropdown, property.Widget.Type);
        }
    }
}
