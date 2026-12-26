using System.Activities;
using System.Activities.Statements;
using System.Activities.Validation;
using System.Diagnostics;
using Super.Extensions;
using Super.TestFixtures;
using UiPath.Core;
using UiPath.Core.Activities;
using Xunit;
using static Super.OpenTelemetry.Activities.Tests.TestJob;
using Activity = System.Activities.Activity;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>Metrics of a job as a collector receives them.</summary>
public sealed class MetricTests
{
    private const string Delta = "OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE", Overflow = "otel.metric.overflow";

    private static TestJob Job(Receiver receiver) => new(receiver.Address, metrics: true);

    private static Dictionary<string, InArgument> Rows(params (string Name, string Value)[] rows) =>
        rows.ToDictionary(static row => row.Name, static row => (InArgument)new InArgument<string>(row.Value));

    private static RecordMetric Record(string name, double value, params (string, string)[] attributes) =>
        new() { MetricName = name, Value = value, Attributes = Rows(attributes) };

    private static IncrementCounter Count(string name, double by = 1, params (string, string)[] attributes) =>
        new() { CounterName = name, Increment = by, Attributes = Rows(attributes) };

    private static TryCatch Recover(Activity step) => new() { Try = step, Catches = { new Catch<Exception> { Action = new() } } };

    /// <summary>The points with a value. A cumulative series also has a first point that is zero.</summary>
    private static ReceivedPoint[] Of(Receiver receiver, string name) =>
        receiver.Points.Where(point => point.Name == name && !point.IsBaseline).ToArray();

    private static ReceivedPoint One(Receiver receiver, string name) => Assert.Single(Of(receiver, name));

    private static IEnumerable<string> Coded(TestJob job, string code) => job.Robot.Entries.Select(static entry => entry.Message).Where(text => text.Contains(code));

    [Fact]
    public void AJobSendsADurationHistogramPerActivityTypeAndOutcome()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Run(Workflow(Work("First"), Work("Second"), Recover(new Fail()), new Delay { Duration = TimeSpan.FromMilliseconds(30) }));

        var durations = Of(receiver, Names.MetricActivityDuration);
        ReceivedPoint Type(string type) => Assert.Single(durations, point => (string)point.Attributes[Names.ActivityType] == type);
        Assert.Equal((2ul, "Closed"), (Type("WriteMessage").Count, Type("WriteMessage").Attributes[Names.ActivityState]));
        Assert.Equal((1ul, "Faulted"), (Type("Fail").Count, Type("Fail").Attributes[Names.ActivityState]));
        // Containers have a duration too.
        Assert.Equal(1ul, Type("Sequence").Count);
        var delay = Type("Delay");
        Assert.InRange(delay.Sum!.Value, 0.02, 10);
        Assert.Equal(delay.Count, delay.Buckets.Aggregate((sum, next) => sum + next));
        Assert.Equal(delay.Bounds.Length + 1, delay.Buckets.Length);
        Assert.True(delay.Buckets[Array.FindIndex(delay.Bounds, bound => delay.Sum <= bound)] == 1);
        Assert.All(durations, point =>
        {
            Assert.Equal(("histogram", "s", 2), (point.Kind, point.Unit, point.Temporality));
            Assert.Equal([Names.ActivityState, Names.ActivityType, Names.WorkflowFile], point.Attributes.Keys.Order());
            Assert.Equal("Main.xaml", point.Attributes[Names.WorkflowFile]);
            Assert.Equal(TelemetrySchema.Url, point.SchemaUrl);
            // Extremes since the start of a series would not describe the interval.
            Assert.Null(point.Range);
        });

        var fault = One(receiver, Names.MetricActivityFaults);
        Assert.Equal(("sum", true, "{fault}", 1d), (fault.Kind, fault.Monotonic, fault.Unit, fault.Value));
        Assert.Equal(("System.InvalidOperationException", "Fail", true),
            (fault.Attributes[Names.ErrorType], fault.Attributes[Names.ActivityType], fault.Attributes[Names.FaultHandled]));
        var run = One(receiver, Names.MetricJobDuration);
        Assert.Equal((1ul, "Closed", "Main.xaml"), (run.Count, run.Attributes[Names.RunOutcome], run.Attributes[Names.WorkflowFile]));
        Assert.True(run.Sum >= delay.Sum);
        Assert.Empty(job.Warnings);
        // The same job still sends its trace.
        Assert.Single(receiver.Spans, static span => span.Kind == 2);
    }

    [Fact]
    public void AnUnhandledExceptionGivesTheJobItsOutcome()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        Assert.Throws<InvalidOperationException>(() => job.Run(Workflow(new Fail())));
        Assert.Equal("Faulted", One(receiver, Names.MetricJobDuration).Attributes[Names.RunOutcome]);
        Assert.Contains(Of(receiver, Names.MetricActivityFaults), static point => false.Equals(point.Attributes[Names.FaultHandled]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnIsolatedWorkflowIsNotAnotherJob(bool child)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address, metrics: true) { Child = child };
        job.Run(Workflow(Work("Step")));
        Assert.Equal(child ? 0 : 1, Of(receiver, Names.MetricJobDuration).Length);
        Assert.NotEmpty(Of(receiver, Names.MetricActivityDuration));
    }

    [Fact]
    public void RecordedValuesCarryTheResourceOfTheJob()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Settings[Keys.ResourceAttributes] = "team=finance";
        job.Run(Workflow(
            Record("invoice.amount", 40, ("supplier", "a")), Record("invoice.amount", 2.5, ("supplier", "a")), Record("invoice.amount", 7, ("supplier", "b")),
            new RecordMetric { MetricName = "queue.length", Value = 9, Instrument = MetricInstrument.Gauge, Unit = "{item}" },
            new RecordMetric { MetricName = "queue.length", Value = 3, Instrument = MetricInstrument.Gauge, Unit = "{item}" },
            Count("invoice.pages", 4), new IncrementCounter { CounterName = "invoice.pages" }));
        Assert.Empty(job.Warnings);

        var amounts = Of(receiver, "invoice.amount");
        Assert.Equal([("a", 2ul, 42.5), ("b", 1ul, 7d)],
            amounts.Select(static point => ((string)point.Attributes["supplier"], point.Count, point.Sum!.Value)).Order());
        var length = One(receiver, "queue.length");
        Assert.Equal(("gauge", 3d, "{item}"), (length.Kind, length.Value, length.Unit));
        Assert.Equal(("sum", 5d, true), (One(receiver, "invoice.pages").Kind, One(receiver, "invoice.pages").Value, One(receiver, "invoice.pages").Monotonic));

        // Everything that describes the job, but not what exists once per job.
        var expected = receiver.Spans[0].Resource;
        Assert.Contains(Names.JobKey, expected.Keys);
        Assert.Equal("finance", expected["team"]);
        var instance = (string)Assert.Single(receiver.Points.Select(static point => point.Resource["service.instance.id"]).Distinct());
        Assert.NotEqual(expected["service.instance.id"], instance);
        Assert.StartsWith(Environment.MachineName + "-", instance);
        expected.Remove(Names.JobKey);
        expected["service.instance.id"] = instance;
        Assert.All(receiver.Points, point => Assert.Equal(expected.OrderBy(static pair => pair.Key), point.Resource.OrderBy(static pair => pair.Key)));
        Assert.DoesNotContain(receiver.Points, point => point.Attributes.Values.Concat(point.Resource.Values).Contains(job.Id.ToString()));
    }

    /// <summary>How many of the jobs in <see cref="RunJobs"/> are active at the same time.</summary>
    internal const int Together = 5;

    /// <summary>Jobs that follow each other, then some at the same time, and then the first ones again.</summary>
    internal static async Task<(int Jobs, int Total)> RunJobs(Func<TestJob> create, Action<int>? ended = null)
    {
        const int after = 8;
        int jobs = 0, total = 0;
        void Run(int amount, Action? meet = null)
        {
            using var job = create();
            job.Run(Workflow(Count("orders", amount), Record("order.amount", amount), new Note(meet)));
            Assert.Empty(job.Warnings);
            Interlocked.Increment(ref jobs);
            Interlocked.Add(ref total, amount);
        }

        for (int i = 1; i <= after; i++)
        {
            Run(i);
            ended?.Invoke(i);
        }
        using var barrier = new Barrier(Together);
        await Task.WhenAll(Enumerable.Range(1, Together).Select(i => Task.Factory.StartNew(
            () => Run(100 * i, () => Assert.True(barrier.SignalAndWait(Limit))), TaskCreationOptions.LongRunning)));
        for (int i = 1; i <= after; i++) Run(i);
        return (jobs, total);
    }

    [Fact]
    public async Task JobsAfterEachOtherAndAtTheSameTimeAddUpInPrometheusWithoutASeriesPerJob()
    {
        using var receiver = new Receiver();
        int series = 0;
        var (jobs, total) = await RunJobs(() => Job(receiver), number =>
        {
            // The first job creates the series. Later ones use them again, also with a lower or a higher value.
            int now = new PrometheusModel(receiver.Requests).Count;
            if (number == 1) series = now;
            Assert.Equal(series, now);
        });

        var points = receiver.Points;
        var stored = new PrometheusModel(receiver.Requests);
        Assert.Equal((21, 1572), (jobs, total));
        Assert.Equal(total, stored.Increase("orders"));
        Assert.Equal((jobs, total), ((int)stored.Increase("order.amount_count"), (int)stored.Increase("order.amount_sum")));
        Assert.Equal(jobs, stored.Increase(Names.MetricJobDuration + "_count", Names.RunOutcome + "=Closed"));
        Assert.Equal(jobs, stored.Increase(Names.MetricActivityDuration + "_count", "=Note"));
        // As many identities as jobs that ran at once, and not one per job.
        Assert.Equal(Together, points.Select(static point => point.Resource["service.instance.id"]).Distinct().Count());
        Assert.InRange(stored.Count, series, Together * series);
    }

    /// <summary>Two jobs that run at the same time for different users of one computer.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("robot-7")]
    public async Task JobsOfTwoUsersOnOneComputerDoNotMix(string? instance)
    {
        using var receiver = new Receiver();
        var model = new PrometheusModel();
        receiver.Answer = index => Receiver.IsMetrics(receiver.Requests[index]) && Locked(model, () => model.Store(receiver.Requests[index].Body)) != null
            ? Receiver.Reply(400) : Receiver.Reply(200);
        var (usual, folders) = (MetricSlot.Folder, Directory.CreateTempSubdirectory("super-users-"));
        try
        {
            // The identity is chosen in the first step, so the second job starts after the first one has its own.
            using ManualResetEventSlim first = new(), second = new();
            void Run(string user, int amount, Action meet)
            {
                using var job = Job(receiver);
                if (instance != null) job.Settings[Keys.ResourceAttributes] = "service.instance.id=" + instance;
                MetricSlot.Folder = Path.Combine(folders.FullName, user);
                job.Run(Workflow(Count("orders", amount), new Note(meet), Count("orders", 1)));
                Assert.Empty(job.Warnings);
            }
            var one = Task.Factory.StartNew(() => Run("a", 100, () => { first.Set(); Assert.True(second.Wait(Limit)); }), TaskCreationOptions.LongRunning);
            Assert.True(first.Wait(Limit));
            Run("b", 20, static () => { });
            second.Set();
            await one;
        }
        finally
        {
            MetricSlot.Folder = usual;
            folders.Delete(recursive: true);
        }
        Assert.Equal(122, model.Increase("orders"));
        Assert.Equal(2, receiver.Points.Select(static point => point.Resource["service.instance.id"]).Distinct().Count());
    }

    /// <summary>One export that is too large for a request, and one whose answer gets lost after the backend stored it.</summary>
    internal static async Task<(int Large, int Orders)> SendLargeAndRepeated(string address, string service)
    {
        const int series = 3600;
        using var client = new OtlpClient(new HttpClient(), SettingsTests.Read([("OTEL_EXPORTER_OTLP_ENDPOINT", address)], signal: OtlpSignal.Metrics)!);
        var store = new MetricStore(cumulative: true, series, DateTime.UtcNow.AddSeconds(-1));
        int requests = 0;
        Task<OtlpClient.Reply> Export(bool lost = false) => new MetricExport(cumulative: true,
            [new("service.name", service), new("service.instance.id", "one"), new("host.name", "test")], store.Collect(DateTime.UtcNow)).SendAsync(async request =>
            {
                requests++;
                var reply = await client.SendAsync(request, default);
                Assert.True(!lost || reply.Error == null);
                return lost ? new("could not be reached") : reply;
            });
        static Instrument Metric(string name, MetricKind kind) => Instrument.Custom(new(name, kind, 0, null, [], []));

        for (int i = 0; i < series; i++) store.Add(Metric("large", MetricKind.Histogram), 1, [new("a", i % 90), new("b", "A text of a usual length " + i / 90)]);
        Assert.Null((await Export()).Error);
        Assert.Equal(4, requests);
        store.Add(Metric("orders", MetricKind.Counter), 7, []);
        Assert.NotNull((await Export(lost: true)).Error);
        store.Add(Metric("orders", MetricKind.Counter), 1, []);
        Assert.Null((await Export()).Error);
        return (series, 8);
    }

    [Fact]
    public async Task LargeAndRepeatedExportsAddUpInPrometheus()
    {
        using var receiver = new Receiver();
        var model = new PrometheusModel();
        receiver.Answer = index => Receiver.Reply(model.Store(receiver.Requests[index].Body) == null ? 200 : 400);
        var (large, orders) = await SendLargeAndRepeated(receiver.Address, "Large");
        Assert.Equal((large, orders), ((int)model.Increase("large_count"), (int)model.Increase("orders")));
    }

    private static T Locked<T>(object gate, Func<T> action)
    {
        lock (gate) return action();
    }

    /// <summary>The first request of a job fails, before or after the backend stored it. The next one of the same job has everything.</summary>
    [Theory]
    [InlineData("error")]
    [InlineData("no answer")]
    public void ALaterRequestRepeatsWhatAFailedOneHad(string failure)
    {
        using var receiver = new Receiver();
        var model = new PrometheusModel();
        bool down = false;
        int metrics = 0;
        receiver.Answer = index =>
        {
            var request = receiver.Requests[index];
            if (!Receiver.IsMetrics(request)) return Receiver.Reply(200);
            if (down && failure == "error") return Receiver.Reply(500);
            bool stored = model.Store(request.Body) == null;
            if (down) return Receiver.Hangup;
            Interlocked.Increment(ref metrics);
            return Receiver.Reply(stored ? 200 : 400);
        };
        using (var earlier = Job(receiver)) earlier.Run(Workflow(Count("both", 5)));

        using var job = Job(receiver);
        // The time limit also covers the repetitions of the client.
        job.Settings[Keys.TimeoutMs] = 1000;
        down = true;
        int sent = receiver.Requests.Count(Receiver.IsMetrics);
        using (new Variables(("OTEL_METRIC_EXPORT_INTERVAL", "300")))
            job.Run(Workflow(Count("only.before", 7), Count("both", 7), new Delay { Duration = TimeSpan.FromMilliseconds(400) }, Work("Export"), new Note(() =>
            {
                for (var time = Stopwatch.StartNew(); !job.Warnings.Any() && time.Elapsed < Limit; Thread.Sleep(10)) { }
                down = false;
            }), Count("both", 1)));
        Assert.True(receiver.Requests.Count(Receiver.IsMetrics) > sent + 1);
        Assert.Single(job.Warnings, static text => text.Contains("The metrics address"));
        Assert.Equal((7, 13), ((int)model.Increase("only.before"), (int)model.Increase("both")));
        Assert.Equal(2, model.Increase(Names.MetricJobDuration + "_count"));
    }

    /// <summary>Works with the run of its job.</summary>
    private sealed class Within(Action<CodeActivityContext, Activity> action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action(context, this);
    }

    [Fact]
    public void AnExportThatFindsAFullQueueIsNotLost()
    {
        const string secret = "Pq7-synthetic-Zk9";
        using var receiver = new Receiver();
        using var open = new ManualResetEventSlim();
        var model = new PrometheusModel();
        receiver.Answer = index =>
        {
            var request = receiver.Requests[index];
            if (!Receiver.IsMetrics(request)) return Receiver.Reply(200);
            open.Wait(Limit);
            return Receiver.Reply(model.Store(request.Body) == null ? 200 : 400);
        };
        using var job = Job(receiver);
        job.Settings[Keys.TimeoutMs] = 60_000;
        int count = 0;
        using (new Variables(("OTEL_METRIC_EXPORT_INTERVAL", "1")))
            job.Run(Workflow(new Within((context, step) =>
            {
                SuperSinkStatus Metrics() => SuperExtensions.StatusForRun(context).Sinks.Single(static sink => sink.Name == MetricExporter.SinkName);
                void Until(Func<bool> done, Action? action = null)
                {
                    for (var time = Stopwatch.StartNew(); !done(); Thread.Sleep(1))
                    {
                        Assert.True(time.Elapsed < Limit);
                        action?.Invoke();
                    }
                }
                Until(() => Metrics().Dropped > 0, () =>
                {
                    CustomMetrics.Record(context, step, MetricKind.Counter, "orders", 1, null, [new("note", "token " + secret)]);
                    count++;
                });
                open.Set();
                Until(() => Metrics().Pending == 0);
                // The rest of the series has to move, because its text can have a part of this credential.
                ((RunConfiguration)SuperExtensions.SettingsForRun(context)).Protect(secret);
            })));
        Assert.Equal(count, model.Increase("orders"));
        // The export without a place had at least the last value.
        Assert.InRange(model.Increase("orders", Overflow), 1, count - 1);
    }

    [Fact]
    public void AnIdentityStaysTakenUntilTheLastRequestIsOver() => MetricStoreTests.InFolder(_ =>
    {
        using var receiver = new Receiver { Answer = static _ => Receiver.Reply(400) };
        using var log = new ManualResetEventSlim();
        using var job = Job(receiver);
        job.Settings[Keys.FlushTimeoutSeconds] = 1;
        // The worker cannot react to the end of its time.
        job.Robot.Logging = message => { if (message.Contains("The metrics address")) log.Wait(Limit); };
        job.Run(Workflow(Count("orders")));
        int? Next()
        {
            var slot = MetricSlot.Acquire();
            slot.Release(slot.Start);
            return slot.Index;
        }
        Assert.Equal(1, Next());
        log.Set();
        for (var time = Stopwatch.StartNew(); Next() != 0; Thread.Sleep(10)) Assert.True(time.Elapsed < Limit);
    });

    [Fact]
    public void AWorkflowInstanceInsideAJobIsNotAnotherJob()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        var item = new QueueItem { QueueName = "Orders" };
        SetTransactionStatus Done() => new() { TransactionItem = new(_ => item), Status = ProcessingStatus.Successful, Reason = new("") };
        GetQueueItem Take() => new() { Take = () => item };
        // As in the REFramework, one file takes the item and another one sets its status.
        job.Run(Workflow(new Note(() => job.Run(Workflow(Take(), new Delay { Duration = TimeSpan.FromMilliseconds(20) }))),
            new Note(() => job.Run(Workflow(Done()))), Take(), new Note(() => Assert.Throws<InvalidOperationException>(() => job.Run(Workflow(Done(), new Fail()))))));

        var run = One(receiver, Names.MetricJobDuration);
        Assert.Equal((1ul, "Closed"), (run.Count, run.Attributes[Names.RunOutcome]));
        var model = new PrometheusModel(receiver.Requests);
        Assert.Equal((1, 2, 2), ((int)model.Increase(Names.MetricJobDuration + "_count"), (int)model.Increase(Names.MetricTransactionsCompleted),
            (int)model.Increase(Names.MetricTransactionDuration + "_count")));
        // The next part or run of the same job counts again.
        job.Run(Workflow(Work("Step")));
        Assert.Equal(2, new PrometheusModel(receiver.Requests).Increase(Names.MetricJobDuration + "_count"));
    }

    /// <summary>Two jobs report a gauge at the same time, and a later one reports a lower value.</summary>
    internal static async Task RunGauges(Func<TestJob> create)
    {
        using var barrier = new Barrier(2);
        void Run(double value, Action? meet = null)
        {
            using var job = create();
            job.Run(Workflow(new RecordMetric { MetricName = "invoice.backlog", Value = value, Instrument = MetricInstrument.Gauge }, new Note(meet)));
            Assert.Empty(job.Warnings);
        }
        await Task.WhenAll(new[] { 50, 50 }.Select(value => Task.Factory.StartNew(
            () => Run(value, () => Assert.True(barrier.SignalAndWait(Limit))), TaskCreationOptions.LongRunning)));
        Run(3);
    }

    [Fact]
    public async Task AGaugeKeepsTheLastValueOfEachPlace()
    {
        using var receiver = new Receiver();
        await RunGauges(() => Job(receiver));
        // So max(last_over_time(...)) is not the newest value. docs/metrics.md explains the query.
        Assert.Equal([3d, 50d], new PrometheusModel(receiver.Requests).Last("invoice.backlog"));
    }

    /// <summary>Meets the other jobs, so that all are active at the same time.</summary>
    internal sealed class Note(Action? action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action?.Invoke();
    }

    [Theory]
    [InlineData("Azure Monitor", null, 1)]
    [InlineData("Datadog", null, 1)]
    [InlineData("Prometheus", null, 2)]
    [InlineData("OpenTelemetry Collector", null, 2)]
    [InlineData(null, null, 2)]
    [InlineData("Azure Monitor", "cumulative", 2)]
    [InlineData("Prometheus", "Delta", 1)]
    [InlineData(null, "lowmemory", 1)]
    public void ThePresetSelectsTheTemporalityAndASettingOverridesIt(string? preset, string? setting, int expected)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        if (preset != null) job.Settings[Keys.Preset] = preset;
        if (setting != null) job.Settings[Keys.MetricTemporality] = setting;
        using (new Variables(("SUPER_OPENTELEMETRY_API_KEY", preset == "Datadog" ? "synthetic-token" : null)))
            job.Run(Workflow(Count("pages", 3), Record("amount", 5), Record("amount", 7)));
        Assert.Empty(job.Warnings);

        Assert.All(receiver.Points, point => Assert.Equal(expected, point.Temporality));
        var amount = One(receiver, "amount");
        Assert.True(amount.Start < amount.Time);
        Assert.Equal((2ul, 12d), (amount.Count, amount.Sum));
        // Only a delta names the extremes of its interval, and only a cumulative series starts with a zero.
        Assert.Equal(expected == 1 ? (5d, 7d) : null, amount.Range);
        Assert.Equal(expected == 2, receiver.Points.Any(static point => point.IsBaseline));
        Assert.All(receiver.Points.Where(static point => point.IsBaseline), static point => Assert.Equal((0d, 0ul), (point.Value, point.Count)));
    }

    [Theory]
    [InlineData("Datadog", "CUMULATIVE", true, 0)]
    [InlineData("Datadog", "cumulative", true, 0)]
    [InlineData("Datadog", "", false, 0)]
    [InlineData("Datadog", "hourly", false, 1)]
    [InlineData("Prometheus", "Delta", false, 0)]
    [InlineData("Prometheus", "LowMemory", false, 0)]
    [InlineData("Prometheus", "hourly", true, 1)]
    public void TheStandardVariableRanksAboveThePreset(string preset, string variable, bool cumulative, int warned)
    {
        var warnings = new List<string>();
        var settings = SettingsTests.Read([("SUPER_OPENTELEMETRY_PRESET", preset), ("SUPER_OPENTELEMETRY_API_KEY", preset == "Datadog" ? "synthetic-token" : ""),
            ("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:4318"), (Delta, variable)], warnings, signal: OtlpSignal.Metrics)!;
        Assert.Equal(cumulative, settings.Cumulative);
        Assert.Equal(warned, warnings.Count);
    }

    [Fact]
    public void TheStandardVariableRanksAboveTheProjectAndAWrongValueWarns()
    {
        OtlpSettings Read(string? variable, List<string> warnings) => SettingsTests.Read(
            [("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:4318"), (Delta, variable ?? "")], warnings,
            project: new() { [Keys.MetricTemporality] = "delta" }, signal: OtlpSignal.Metrics)!;
        var warnings = new List<string>();
        Assert.False(Read(null, warnings).Cumulative);
        Assert.True(Read("CUMULATIVE", warnings).Cumulative);
        Assert.Empty(warnings);
        Assert.True(Read("hourly", warnings).Cumulative);
        Assert.Contains("cumulative or delta", Assert.Single(warnings));
        var settings = SettingsTests.Read([("OTEL_EXPORTER_OTLP_METRICS_ENDPOINT", "http://127.0.0.1:4318/x"),
            ("OTEL_METRIC_EXPORT_INTERVAL", "1500")], warnings, signal: OtlpSignal.Metrics)!;
        Assert.Equal(("http://127.0.0.1:4318/x", 1.5), (settings.Endpoint.AbsoluteUri, settings.ExportInterval.TotalSeconds));
        Assert.Equal(60, SettingsTests.Read([("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:4318"), ("OTEL_METRIC_EXPORT_INTERVAL", "soon")],
            warnings, signal: OtlpSignal.Metrics)!.ExportInterval.TotalSeconds);
        Assert.Contains("OTEL_METRIC_EXPORT_INTERVAL", warnings[^1]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ValuesBeyondTheLimitGoToOneSeriesWithOneMessage(int temporality)
    {
        const int values = 40, limit = OtlpSettings.MinSeriesLimit;
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Settings[Keys.MetricSeriesLimit] = limit;
        job.Settings[Keys.MetricTemporality] = temporality == 1 ? "delta" : "cumulative";
        job.Run(Workflow([.. Enumerable.Range(0, values).SelectMany(static i => new Activity[] { Count("orders", 1, ("order", $"No. {i}")), Record("amount", i, ("order", $"No. {i}")) })]));

        var orders = Of(receiver, "orders");
        Assert.Equal(limit + 1, orders.Length);
        var rest = Assert.Single(orders, static point => point.Attributes.ContainsKey(Overflow));
        Assert.Equal([new(Overflow, true)], rest.Attributes);
        // Nothing is lost from the sum.
        Assert.Equal((values - limit, values), ((int)rest.Value, (int)orders.Sum(static point => point.Value)));
        Assert.Equal(values, Of(receiver, "amount").Sum(static point => (int)point.Count));
        Assert.Contains("10 series", Assert.Single(Coded(job, "SUPER-D046")));
        Assert.DoesNotContain("No. ", Assert.Single(job.Warnings));
        // Metrics of the job itself have room of their own.
        Assert.DoesNotContain(Of(receiver, Names.MetricActivityDuration), static point => point.Attributes.ContainsKey(Overflow));
    }

    private static Sequence Transaction(string? queue, ProcessingStatus status, ErrorType error = ErrorType.Business, string name = "Set status", bool set = true)
    {
        var item = new Variable<QueueItem>("item");
        var steps = new Sequence
        {
            Variables = { item },
            Activities = { new GetQueueItem { Take = () => queue == null ? null : new() { QueueName = queue }, TransactionItem = new(item) }, new Delay { Duration = TimeSpan.FromMilliseconds(20) } }
        };
        if (set) steps.Activities.Add(new SetTransactionStatus { DisplayName = name, TransactionItem = new(item), Status = status, ErrorType = error, Reason = new("") });
        return steps;
    }

    [Fact]
    public void QueueTransactionsHaveADurationAndACountPerQueueAndStatus()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Settings[Keys.MetricQueues] = "invoices, Orders";
        job.Run(Workflow(
            Transaction("Orders", ProcessingStatus.Successful), Transaction("Orders", ProcessingStatus.Successful),
            Transaction("Orders", ProcessingStatus.Failed), Transaction("Invoices", ProcessingStatus.Failed, ErrorType.Application),
            Transaction("Customer 4711", ProcessingStatus.Successful), Transaction("Orders", ProcessingStatus.Successful, name: "Private: status"),
            // An empty queue and an item that never gets a status.
            Transaction(null, ProcessingStatus.Successful, set: false), Transaction("Orders", ProcessingStatus.Successful, set: false)));
        Assert.Empty(job.Warnings);

        static (object?, object, object?) Key(ReceivedPoint point) => (point.Attributes.GetValueOrDefault(Names.MessagingDestinationName),
            point.Attributes[Names.TransactionStatus], point.Attributes.GetValueOrDefault(Names.TransactionExceptionType));
        (object?, object, object?, double)[] expected =
        [
            ("Orders", "Successful", null, 2), ("Orders", "Failed", "Business", 1), ("Invoices", "Failed", "Application", 1),
            ("_OTHER", "Successful", null, 1), (null, "Successful", null, 1),
        ];
        var count = Of(receiver, Names.MetricTransactionsCompleted);
        Assert.Equal(expected, count.Select(static point => (Key(point).Item1, Key(point).Item2, Key(point).Item3, point.Value)));
        Assert.All(count, static point => Assert.Equal("{transaction}", point.Unit));
        var durations = Of(receiver, Names.MetricTransactionDuration);
        Assert.Equal(expected, durations.Select(static point => (Key(point).Item1, Key(point).Item2, Key(point).Item3, (double)point.Count)));
        Assert.All(durations, static point => Assert.InRange(point.Sum!.Value, 0.01, 30));
        Assert.DoesNotContain(receiver.Points, static point => point.Attributes.Values.Contains("Customer 4711"));
    }

    [Fact]
    public void RetryAttemptsAreCounted()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        int left = 2;
        job.Run(Workflow(new RetryScope
        {
            Attempts = 5,
            ActivityBody = new ActivityAction { Handler = new Sequence { Activities = { new Note(() => { if (left-- > 0) throw new TimeoutException(); }) } } },
        }));
        var attempts = Of(receiver, Names.MetricRetryAttempts);
        Assert.Equal([(false, 1d), (true, left < 0 ? attempts.Sum(static point => point.Value) - 1 : -1)],
            attempts.Select(static point => ((bool)point.Attributes[Names.RetryRepeated], point.Value)).Order());
        Assert.True(attempts.Sum(static point => point.Value) >= 3);
        Assert.All(attempts, static point => Assert.Equal(("RetryScope", "{attempt}"), (point.Attributes[Names.ActivityType], point.Unit)));
    }

    [Fact]
    public void TheVolumePolicyDoesNotReduceTheCountsAndHiddenActivitiesStayHidden()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Settings[SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":0,"slowest":0,"exclude":["*.WriteMessage"],"perJob":1}""";
        job.Settings[SuperExtensionsSettingKeys.ActivityRules] = """
            [{"displayName":"Hidden","level":"Off"},{"displayName":"Quiet","level":"Errors"},{"type":"Super.OpenTelemetry.Activities.IncrementCounter","displayName":"Secret count","level":"Off"}]
            """;
        var secret = Count("secret.count");
        secret.DisplayName = "Secret count";
        job.Run(Workflow([.. Enumerable.Range(0, 30).Select(static i => Work("Step " + i)), Work("Quiet"), Work("Hidden"), Recover(new Fail { DisplayName = "Hidden" }), secret]));
        Assert.True(receiver.Spans.Length < 30);
        var durations = Of(receiver, Names.MetricActivityDuration);
        Assert.Equal(31ul, Assert.Single(durations, static point => (string)point.Attributes[Names.ActivityType] == "WriteMessage").Count);
        Assert.DoesNotContain(durations, static point => (string)point.Attributes[Names.ActivityType] == "Fail");
        Assert.Empty(Of(receiver, Names.MetricActivityFaults));
        Assert.Empty(Of(receiver, "secret.count"));
    }

    [Theory]
    [InlineData("SUPER_DISABLED", "true", false)]
    [InlineData("SUPER_DISABLED_EXTENSIONS", "Super.OpenTelemetry.Activities.OpenTelemetryExtension", false)]
    [InlineData("OTEL_SDK_DISABLED", "true", false)]
    [InlineData("SUPER_OPENTELEMETRY_ENABLED", "false", false)]
    [InlineData("SUPER_OPENTELEMETRY_METRICS", "false", true)]
    [InlineData("OTEL_METRICS_EXPORTER", "none", true)]
    public void EachSwitchTurnsMetricsOff(string variable, string value, bool traces)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        var ran = false;
        using (new Variables((variable, value))) job.Run(Workflow(Count("orders"), new Note(() => ran = true)));
        Assert.True(ran);
        Assert.DoesNotContain(receiver.Requests, Receiver.IsMetrics);
        Assert.Equal(traces, receiver.Spans.Length > 0);
        // The activity is there on purpose, so a run without a destination says why it did nothing.
        Assert.Equal(variable == "SUPER_DISABLED" ? 0 : 1, Coded(job, "SUPER-D047").Count());
    }

    [Fact]
    public void MetricsWorkWithoutTraces()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        using (new Variables(("OTEL_TRACES_EXPORTER", "none"))) job.Run(Workflow(Count("orders"), Recover(new Fail())));
        Assert.All(receiver.Requests, static request => Assert.True(Receiver.IsMetrics(request)));
        Assert.Equal(1, One(receiver, "orders").Value);
        Assert.Single(Of(receiver, Names.MetricActivityFaults));
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData("Prometheus", true, false)]
    [InlineData("Sentry", false, true)]
    public void APresetForOneSignalNeedsNoWarning(string preset, bool metrics, bool traces)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Settings[Keys.Preset] = preset;
        using (new Variables(("SUPER_OPENTELEMETRY_API_KEY", preset == "Sentry" ? "synthetic-token" : null))) job.Run(Workflow(Work("Step")));
        Assert.Empty(job.Warnings);
        Assert.Equal((metrics, traces), (receiver.Requests.Any(Receiver.IsMetrics), receiver.Requests.Any(static request => !Receiver.IsMetrics(request))));
    }

    [Fact]
    public async Task EachPartOfASuspendedJobSendsItsOwnValues()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        // A finished item keeps its class, so the parts can run in one process.
        Activity Definition() => Workflow(Count("orders", 2), Work("First"), new WaitForSignal { DisplayName = "Wait" }, Count("orders", 3), Work("Second"));
        var store = new MemoryInstanceStore();
        var id = await SuspendedJobTests.Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, null);
        Assert.Equal("Suspended", One(receiver, Names.MetricJobDuration).Attributes[Names.RunOutcome]);
        Assert.Equal(2, One(receiver, "orders").Value);
        await SuspendedJobTests.Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id);

        var stored = new PrometheusModel(receiver.Requests);
        Assert.Equal(5, stored.Increase("orders"));
        Assert.Equal(2, stored.Increase(Names.MetricActivityDuration + "_count", "=WriteMessage"));
        Assert.Equal((1, 1), ((int)stored.Increase(Names.MetricJobDuration + "_count", "=Suspended"), (int)stored.Increase(Names.MetricJobDuration + "_count", "=Closed")));
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData("cumulative")]
    [InlineData("delta")]
    public void ALongJobSendsAnIntervalWhileItRuns(string temporality)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Settings[Keys.MetricTemporality] = temporality;
        int early = 0;
        using (new Variables(("OTEL_METRIC_EXPORT_INTERVAL", "40")))
            job.Run(Workflow(Count("orders", 2), new Delay { Duration = TimeSpan.FromMilliseconds(60) }, Count("orders", 3), new Note(() =>
            {
                for (var time = Stopwatch.StartNew(); early == 0 && time.Elapsed < Limit; Thread.Sleep(10)) early = Of(receiver, "orders").Length;
            }), Count("orders", 4)));
        Assert.InRange(early, 1, 2);
        var orders = Of(receiver, "orders");
        Assert.True(orders.Length >= 2);
        Assert.Equal(9, temporality == "delta" ? orders.Sum(static point => point.Value) : orders[^1].Value);
        // No interval overlaps the one before it.
        foreach (var (last, next) in orders.Zip(orders.Skip(1)))
        {
            Assert.True(last.Time < next.Time);
            if (temporality == "delta") Assert.True(last.Time <= next.Start);
            else Assert.Equal(last.Start, next.Start);
        }
        if (temporality == "cumulative") Assert.Equal(9, new PrometheusModel(receiver.Requests).Increase("orders"));
    }

    [Theory]
    [InlineData("1st", null)]
    [InlineData("a b", null)]
    [InlineData("", null)]
    [InlineData("otel.count", null)]
    [InlineData("UiPath.count", null)]
    [InlineData(TelemetrySchema.Prefix + "activity.duration", null)]
    [InlineData("amount", "two words")]
    [InlineData("amount", "€")]
    public void AWrongNameOrUnitIsAValidationErrorAndDoesNothingAtRunTime(string name, string? unit)
    {
        foreach (var step in new Activity[] { new RecordMetric { MetricName = name, Value = 1, Unit = unit }, new IncrementCounter { CounterName = name, Unit = unit } })
        {
            var errors = ActivityValidationServices.Validate(new Sequence { Activities = { step } }).Errors;
            Assert.Contains(unit == null ? "name of a metric" : "unit of a metric", Assert.Single(errors).Message);
        }
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Run(Workflow(new Note(() =>
        {
            Assert.False(SuperCode.IncrementCounter(name, 1, unit));
            Assert.False(SuperCode.RecordMetric(name, 1, unit));
        })));
    }

    [Fact]
    public void OtherMistakesAreValidationErrorsToo()
    {
        static string[] Errors(Activity step) => ActivityValidationServices.Validate(new Sequence { Activities = { step } })
            .Errors.Select(static error => error.Message).ToArray();
        Assert.Contains("Value", Assert.Single(Errors(new RecordMetric { MetricName = "a" })));
        Assert.Contains("instrument", Assert.Single(Errors(new RecordMetric { MetricName = "a", Value = 1, Instrument = (MetricInstrument)7 })));
        Assert.Contains("16", Assert.Single(Errors(Record("a", 1, [.. Enumerable.Range(0, 17).Select(static i => ("k" + i, "v"))]))));
        Assert.Contains("'exception.'", Assert.Single(Errors(Count("a", 1, ("exception.type", "v")))));
        Assert.Empty(Errors(new IncrementCounter { CounterName = "a/b-c_d.e", Attributes = null!, Unit = " {page} " }));
    }

    [Fact]
    public void AWrongValueIsIgnoredWithOneWarning()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        var ran = false;
        job.Run(Workflow(Record("amount", double.NaN), Record("amount", double.PositiveInfinity), Count("pages", -1), Count("amount"),
            Record("amount", 1), new RecordMetric { MetricName = "AMOUNT", Value = 1, Unit = "EUR" }, new Note(() => ran = true)));
        Assert.True(ran);
        Assert.Single(Coded(job, "SUPER-D047"));
        Assert.DoesNotContain(receiver.Points, static point => point.Name == "pages");
        // The first use of a name decides what it is.
        Assert.Equal(("sum", 1d), (One(receiver, "amount").Kind, One(receiver, "amount").Value));
    }

    [Theory]
    [InlineData("dormant")]
    [InlineData("missing")]
    [InlineData("unsampled")]
    public void WithoutADestinationTheStepsRunAndOneWarningExplainsIt(string reason)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(reason == "dormant" ? null : receiver.Address, metrics: true);
        var workflow = Workflow(Count("orders"), Record("amount", 1));
        if (reason == "missing") workflow.Activities.RemoveAt(0);
        if (reason == "unsampled") ((SuperInitialize)workflow.Activities[0]).TraceParent = new("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-00");
        job.Run(workflow);
        Assert.Equal(reason == "unsampled" ? 0 : 1, Coded(job, "SUPER-D047").Count());
        // The caller decides about traces only.
        Assert.Equal(reason == "unsampled", receiver.Points.Length > 0);
        Assert.Empty(receiver.Spans);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoCredentialLeavesWithAMetric(bool read)
    {
        const string secret = "Pq7-synthetic-Zk9";
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Settings[Keys.MetricTemporality] = "delta";
        var root = Workflow(Count("orders", 1, ("password", "hunter"), ("place", "north")), Record("amount", 1, ("note", "token " + secret)),
            Count("parts", 1, (secret, "x")), Count(secret), Transaction("Queue " + secret, ProcessingStatus.Successful));
        // The names and attributes above were recorded before the workflow learned the credential.
        root.Activities.Add(new CustomSpanTests.Learn(secret, read));
        root.Activities.Add(Count("orders", 1, ("place", secret)));
        job.Run(root);

        foreach (var request in receiver.Requests) Assert.DoesNotContain(secret, System.Text.Encoding.UTF8.GetString(request.Body));
        Assert.DoesNotContain(receiver.Points, static point => point.Attributes.Values.Contains("hunter"));
        var orders = Of(receiver, "orders");
        Assert.Equal(2, orders.Sum(static point => point.Value));
        Assert.Contains(orders, static point => "north".Equals(point.Attributes.GetValueOrDefault("place")));
        // The number stays, without the text.
        Assert.Equal([new(Overflow, true)], One(receiver, "amount").Attributes);
        Assert.Equal([new(Overflow, true)], One(receiver, "parts").Attributes);
    }

    // Super Initialize can bring other rules than the host, so an attribute from before it stays out.
    [Fact]
    public void AfterOtherSettingsOnlyTheNumberOfAnEarlierValueLeaves()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        var root = new Sequence { Activities = { Count("orders", 1, ("place", "north")), Initialize(), Count("orders", 2, ("place", "south")) } };
        using (var supplied = new OpenTelemetryExtension(new ProjectSettings(new() { [Keys.Endpoint] = receiver.Address, [Keys.MetricTemporality] = "delta" })))
        {
            var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [supplied]);
            invoker.Extensions.Add(job.Executor);
            invoker.Invoke(Limit);
        }
        Assert.Equal(["True=1", "south=2"], Of(receiver, "orders").OrderBy(static point => point.Value)
            .Select(static point => $"{Assert.Single(point.Attributes).Value}={point.Value}"));
    }

    [Fact]
    public void ACodedWorkflowRecordsMetricsToo()
    {
        using var receiver = new Receiver();
        using (var supplied = new OpenTelemetryExtension(new ProjectSettings(new() { [Keys.Endpoint] = receiver.Address })))
        using (var run = CodedRun.Begin("Main", extensions: [supplied]))
        {
            Assert.True(run.IncrementCounter("orders", 2, "{order}", new Dictionary<string, object?> { ["place"] = "north" }));
            SuperCode.Step("Work", () =>
            {
                Assert.True(SuperCode.IncrementCounter("orders", 1, "{order}", new Dictionary<string, object?> { ["place"] = "north" }));
                Assert.True(SuperCode.RecordMetric("queue.length", 4, instrument: MetricInstrument.Gauge));
                Assert.True(SuperCode.RecordMetric("amount", 12.5, "EUR"));
                Assert.False(SuperCode.IncrementCounter("orders", -1));
            });
            run.Complete();
        }
        var orders = One(receiver, "orders");
        Assert.Equal((3d, "{order}", "north"), (orders.Value, orders.Unit, orders.Attributes["place"]));
        Assert.Equal(("gauge", 4d), (One(receiver, "queue.length").Kind, One(receiver, "queue.length").Value));
        Assert.Equal((1ul, 12.5), (One(receiver, "amount").Count, One(receiver, "amount").Sum));
        Assert.Single(Of(receiver, Names.MetricJobDuration));
        Assert.False(SuperCode.RecordMetric("amount", 1));
        Assert.False(SuperCode.IncrementCounter("orders"));
    }

    [Fact]
    public void ACodedWorkflowLearnsWhetherItsValueCounts()
    {
        using var receiver = new Receiver();
        using (var supplied = new OpenTelemetryExtension(new ProjectSettings(new() { [Keys.Endpoint] = receiver.Address })))
        using (var run = CodedRun.Begin("Main", extensions: [supplied]))
        {
            // No unit has several forms. In XAML an empty box is one of them.
            Assert.True(run.RecordMetric("amount", 1));
            Assert.True(run.RecordMetric("amount", 2, ""));
            Assert.True(run.RecordMetric("amount", 4, "  "));
            Assert.True(run.IncrementCounter("pages", 1, "{page}"));
            Assert.True(run.IncrementCounter("pages", 2, " {page} "));
            // The first use of a name decides what it is.
            Assert.False(run.RecordMetric("amount", 8, "EUR"));
            Assert.False(run.RecordMetric("pages", 8, "{page}"));
            Assert.False(run.RecordMetric("AMOUNT", 8, instrument: MetricInstrument.Gauge));
            run.Complete();
        }
        Assert.Equal((3ul, 7d, null), (One(receiver, "amount").Count, One(receiver, "amount").Sum, One(receiver, "amount").Unit));
        Assert.Equal((3d, "{page}"), (One(receiver, "pages").Value, One(receiver, "pages").Unit));
    }

    [Fact]
    public void AFailedDeliveryGivesOneWarningWithoutAnAddress()
    {
        using var receiver = new Receiver { Answer = static _ => Receiver.Reply(400) };
        using var job = Job(receiver);
        using (new Variables(("OTEL_TRACES_EXPORTER", "none"), ("OTEL_METRIC_EXPORT_INTERVAL", "1")))
            // The clock of Windows moves about every 16 ms.
            job.Run(Workflow(Count("orders"), new Delay { Duration = TimeSpan.FromMilliseconds(50) }, Count("orders")));
        Assert.True(receiver.Requests.Length > 1);
        var warning = Assert.Single(job.Warnings, static text => text.Contains("The metrics address"));
        Assert.DoesNotContain(receiver.Address, warning);
    }

    [Fact]
    public void TheFlushOfBothSignalsSharesOneTimeLimit()
    {
        using var receiver = new Receiver { Answer = static _ => Receiver.Silence };
        using var job = Job(receiver);
        job.Settings[Keys.FlushTimeoutSeconds] = 1;
        var time = Stopwatch.StartNew();
        job.Run(Workflow(Count("orders")));
        // The start of a run takes a while on a slow agent. Two full limits would take longer.
        Assert.InRange(time.Elapsed.TotalSeconds, 0.9, 1.9);
        // Its identity stays taken until the exporter gives up on the request.
        Assert.Contains(job.Warnings, static text => text.Contains("flush timed out"));
    }
}
