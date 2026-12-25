using System.Activities;
using System.Activities.Statements;
using Super.Extensions;
using Xunit;
using static Super.AppInsights.Activities.Tests.TransactionJob;
using Activity = System.Activities.Activity;

namespace Super.AppInsights.Activities.Tests;

/// <summary>The volume policy is the only selection. The Azure SDK sends all that it keeps.</summary>
public sealed class SamplingTests : IDisposable
{
    private const string Sampler = "OTEL_TRACES_SAMPLER";
    private readonly TestIngestion _receiver = new();
    private readonly AzureMonitorEventSink _sender;

    public SamplingTests()
    {
        // The SDK reads this variable for each provider that it builds. It must not select anything here.
        Environment.SetEnvironmentVariable(Sampler, "always_off");
        _sender = new($"InstrumentationKey={Guid.NewGuid()}", null, null, _receiver.Transport);
    }

    public void Dispose()
    {
        _sender.Dispose();
        _receiver.Dispose();
        Environment.SetEnvironmentVariable(Sampler, null);
    }

    private Received[] Items()
    {
        // A sampled item would say how many others it stands for.
        Assert.All(_receiver.Events, item => Assert.False(item.TryGetProperty("sampleRate", out _)));
        return _receiver.Events.Select(item => Received.Parse(item.GetRawText())).Where(item => item.Kind != "MetricData").ToArray();
    }

    private sealed class Recorder : ISpanSink
    {
        internal List<SpanRecord> Spans { get; } = [];
        public string Name => "Recorder";
        public bool AppliesTo(Activity activity) => false;
        bool ISpanSink.AcceptsSpans => true;
        void ISpanSink.OnSpan(SpanRecord span) => Spans.Add(span);
        void ISpanSink.FlushSpans() { }
    }

    [Theory]
    [InlineData("""{"slowRunMs":0}""", 11)]
    [InlineData("""{"successPercent":100,"exclude":[]}""", 17)]
    public void AThousandJobsArriveExactlyAsThePolicyKeepsThem(string policy, int successful)
    {
        const int jobs = 1000;
        // The root, a container that the default policy excludes, and 15 steps.
        Sequence Job(Activity last)
        {
            var root = new Sequence { DisplayName = "Main", Activities = { new Sequence { DisplayName = "Nested", Activities = { last } } } };
            for (int i = 0; i < 14; i++) root.Activities.Insert(0, Work("Step"));
            return root;
        }
        var good = Job(Work("Last"));
        var bad = Job(new Throw { DisplayName = "Last", Exception = new InArgument<Exception>(_ => new InvalidOperationException("Rejected")) });
        var settings = new Settings(new() { [SuperExtensionsSettingKeys.VolumePolicy] = policy });
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), _sender);
        var recorder = new Recorder();
        for (int i = 0; i < jobs; i++)
        {
            var root = i % 10 == 0 ? bad : good;
            var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [extension, recorder], projectSettings: settings);
            if (root == good) invoker.Invoke(WorkflowTestHost.Timeout);
            else Assert.Throws<InvalidOperationException>(() => invoker.Invoke(WorkflowTestHost.Timeout));
        }

        Assert.Equal(0, extension.DroppedEventCount);
        var items = Items();
        // The same spans that the run gave to another exporter.
        Assert.Equal(recorder.Spans.Select(span => (span.TraceId, span.SpanId)).Order(),
            items.Where(item => item.Kind != "ExceptionData").Select(item => (item.Operation!, item.Id)).Order());
        var byJob = items.GroupBy(item => item.Operation).ToArray();
        Assert.Equal(jobs, byJob.Length);
        Assert.Equal(jobs / 10, byJob.Count(job => job.Any(item => item.Kind == "ExceptionData")));
        Assert.All(byJob, job =>
        {
            bool failed = job.Any(item => item.Kind == "ExceptionData");
            Assert.Equal(!failed, Assert.Single(job, item => item.Kind == "RequestData").Success);
            var steps = job.Where(item => item.Kind == "RemoteDependencyData").ToArray();
            // A failed job is complete. The faulted container also passes the filter for containers.
            Assert.Equal(failed ? 17 : successful, steps.Length);
            if (failed) Assert.Single(steps, item => item.Name == "Last" && !item.Success);
        });
    }

    // The sampler that the SDK adds by default lets five traces per second pass. These leave in one batch,
    // so the speed of the computer does not matter.
    [Fact]
    public void ABurstOfTracesAndEventsArrivesComplete()
    {
        const int traces = 5000;
        var time = DateTime.UtcNow;
        for (int i = 0; i < traces; i++)
        {
            var run = new RunContext(Guid.NewGuid(), new RunMetadata(), ValueRedaction.Default);
            var role = CloudRole.Of(run);
            _sender.TrackSpan(SpanActivity.Convert(new SpanRecord(run, run.Trace.SpanId, null, "Main", time, time) { IsJob = true },
                new(), role, out _), role);
            if (i % 10 == 0) _sender.TrackEvent("Placed", new Dictionary<string, string>(), time, new(role, new(run.TraceId, run.Trace.SpanId, 1)));
        }
        _sender.Flush();
        var items = Items();
        Assert.Equal(traces, items.Where(item => item.Kind == "RequestData").Select(item => item.Operation).Distinct().Count());
        Assert.Equal(traces / 10, items.Count(item => item.Kind == "EventData"));
    }
}
