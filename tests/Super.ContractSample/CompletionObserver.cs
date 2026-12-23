using Super.Extensions;

[assembly: SuperExtension(typeof(Super.ContractSample.CompletionObserver))]

namespace Super.ContractSample;

// The sample project references only Abstractions. A host supplies the queue.
public sealed class RecordingSink : ISink
{
    public List<SinkEvent> Events { get; } = new();

    public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Events.AddRange(batch);
        return ValueTask.CompletedTask;
    }
}

#pragma warning disable SUPEREXP001
public sealed class CompletionObserver : IActivityObserver, IDisposable
{
    // Schema 1.0.0, kept as a literal so this sample needs only Abstractions.
    private const string TraceKey = "io.github.marius_bughiu.super.trace.id";
    private readonly IEventEnricher _enricher = new Correlation();
    private readonly IEventRedactor _redactor = new ApprovedFields();

    public string Name => "Completion sample";
    public int Order => -10;
    public ObserverCapabilities Capabilities => ObserverCapabilities.Lifecycle;
    public Action<SinkEvent>? Publish { get; set; }
    public bool Disposed { get; private set; }

    public void OnRun(RunObservation observation)
    {
        if (observation.Stage != RunStage.Completed) return;
        var item = new SinkEvent("Completed", eventTime: observation.EventTime);
        var enriched = _enricher.Enrich(observation.Run, item);
        if (_redactor.Redact(observation.Run, enriched) is { } approved) Publish?.Invoke(approved);
    }

    public void Dispose()
    {
        Publish = null;
        Disposed = true;
    }

    private sealed class Correlation : IEventEnricher
    {
        public SinkEvent Enrich(IRunContext run, SinkEvent item) =>
            new(item.Name, new Dictionary<string, string> { [TraceKey] = run.TraceId }, item.EventTime);
    }

    private sealed class ApprovedFields : IEventRedactor
    {
        public SinkEvent? Redact(IRunContext run, SinkEvent item) =>
            item.Properties.Keys.All(key => key == TraceKey) ? item : null;
    }
}
#pragma warning restore SUPEREXP001
