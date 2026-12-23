using System.Activities;
using System.Activities.Statements;
using Super.ContractSample;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

#pragma warning disable SUPEREXP001
public sealed class ContractTests
{
    [Fact]
    public void ContractAndSampleNeedOnlyTheFrameworkAndTheContractAssembly()
    {
        var contracts = typeof(ISink).Assembly;
        Assert.Equal("Super.Extensions.Abstractions", contracts.GetName().Name);
        Assert.Empty(contracts.GetManifestResourceNames());
        // Coverlet-instrumented assemblies also reference the .NET Standard facade.
        static bool Framework(string? name) =>
            name == "netstandard" || name?.StartsWith("System.", StringComparison.Ordinal) == true;
        Assert.All(contracts.GetReferencedAssemblies(), reference => Assert.True(Framework(reference.Name), reference.Name));
        Assert.All(typeof(RecordingSink).Assembly.GetReferencedAssemblies(), reference =>
            Assert.True(Framework(reference.Name) || reference.Name == contracts.GetName().Name, reference.Name));
        var forwards = typeof(SuperInitialize).Assembly.GetForwardedTypes();
        Assert.All(new[] { typeof(ISink), typeof(SinkEvent), typeof(SuperExtensionAttribute),
            typeof(RunOutcome), typeof(ActivityState) }, type => Assert.Contains(type, forwards));
    }

    [Fact]
    public void ContractOnlySinkRunsOnTheRuntimeWorker()
    {
        var sink = new RecordingSink();
        using var pipeline = new SinkPipeline(sink);
        using var observer = new CompletionObserver { Publish = item => pipeline.TryEnqueue(item) };
        var root = new Sequence();
        new WorkflowInvoker(root).UseSuperExtensions(root, [SuperExtensions.Adapt(observer)]).Invoke();
        Assert.True(pipeline.Flush());
        var item = Assert.Single(sink.Events);
        Assert.Equal("Completed", item.Name);
        Assert.Equal(DateTimeKind.Utc, item.EventTime?.Kind);
        Assert.Matches("^[0-9a-f]{32}$", item.Properties[TelemetryConventions.TraceId]);
        Assert.False(observer.Disposed);
    }

    [Fact]
    public void ContractSampleKeepsAValidTraceWithACardLikeSubstringOnlyInTheSchemaField()
    {
        var host = JobRuntime.Create(ExecutorFeatureKeys.RunningJobInformation);
        host.JobId = Guid.Parse("afbeabcd-aabb-4abc-8aba-000000000000");
        var trace = host.JobId.ToString("N");
        var sink = new RecordingSink();
        using var pipeline = new SinkPipeline(sink);
        using var observer = new CompletionObserver { Publish = item => pipeline.TryEnqueue(item) };
        var root = new Sequence { Activities = { new SuperInitialize() } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [SuperExtensions.Adapt(observer)]);
        invoker.Extensions.Add(host.Executor);
        invoker.Invoke(TimeSpan.FromSeconds(10));
        Assert.True(pipeline.TryEnqueue(new SinkEvent("Ordinary", new Dictionary<string, string> { ["TraceId"] = trace })));
        Assert.True(pipeline.Flush());
        Assert.Collection(sink.Events,
            item => Assert.Equal(trace, item.Properties[TelemetryConventions.TraceId]),
            item => Assert.NotEqual(trace, item.Properties["TraceId"]));
    }

    [Fact]
    public void AdaptedHostObserverReportsItsIdleSinkAtStartupAndInGetSuperStatus()
    {
        var host = JobRuntime.Create(ExecutorFeatureKeys.LogMessage);
        var sink = new RecordingSink();
        using var observer = new IdleObserver(sink);
        var snapshots = new List<SuperStatus>();
        var status = new Variable<SuperStatus>("status");
        var root = new Sequence
        {
            Variables = { status },
            Activities =
            {
                new SuperInitialize(),
                new GetSuperStatus { Status = new OutArgument<SuperStatus>(status) },
                new AddToCollection<SuperStatus>
                {
                    Collection = new InArgument<ICollection<SuperStatus>>(_ => snapshots),
                    Item = new InArgument<SuperStatus>(status)
                }
            }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [SuperExtensions.Adapt(observer)]);
        invoker.Extensions.Add(host.Executor);
        invoker.Invoke(TimeSpan.FromSeconds(10));

        var startup = Assert.Single(host.Messages, line => line.Contains("binding=initial status=Attached"));
        Assert.Contains("sinks=Orders ", startup);
        var snapshot = Assert.Single(snapshots);
        Assert.Equal(SuperAttachPath.Host, snapshot.Attach?.Path);
        Assert.Equal(typeof(IdleObserver).FullName, Assert.Single(snapshot.Extensions));
        Assert.Equal(new SuperSinkStatus("Orders", 0, 0, 0, 0), Assert.Single(snapshot.Sinks));
        Assert.Empty(sink.Events);
    }

    private sealed class IdleObserver(RecordingSink sink) : IActivityObserver, ISinkExtension, IDisposable
    {
        private const string Label = "Orders";
        private readonly SinkPipeline _pipeline = new(sink, new SinkOptions { DiagnosticName = Label });
        public string Name => "Order observer";
        public string SinkName => Label;
        public ObserverCapabilities Capabilities => ObserverCapabilities.None;
        public void Dispose() => _pipeline.Dispose();
    }

    [Fact]
    public void DeclarationPreservesIdentityAndDisposesOnlyDiscoveredInstancesAfterOrdering()
    {
        var type = typeof(CompletionObserver);
        var assembly = type.Assembly;
        var legacy = new RecordingExtension();
        var host = new Observer("host", 10);
        var registry = ExtensionDiscovery.Discover([assembly, assembly], new HashSet<string> { type.FullName! },
            [SuperExtensions.Adapt(host), legacy]);
        Assert.Equal(3, registry.Count);
        Assert.Same(legacy, registry[1]);
        var first = Assert.IsType<ObserverAdapter>(registry[0]);
        var owned = Assert.IsType<CompletionObserver>(first.Observer);
        Assert.Contains(type.FullName!, ExtensionDiscovery.Describe(first));
        Assert.Contains("Super.ContractSample, Version=", ExtensionDiscovery.Describe(first));
        Assert.Empty(ExtensionDiscovery.Discover([assembly], new HashSet<string> { "Other.Observer" }));
        Assert.Same(first, Assert.Single(ExtensionDiscovery.Discover([assembly], supplied: [first])));
        registry.ReleaseOwned();
        Assert.True(owned.Disposed);
        Assert.False(host.Disposed);
    }

    [Fact]
    public void OrderPreservesTiesAndLegacyInterfaceSlots()
    {
        var calls = new List<string>();
        var root = new Sequence();
        IActivityExtension New(string name, int order) => SuperExtensions.Adapt(new Observer(name, order, calls));
        new WorkflowInvoker(root).UseSuperExtensions(root,
            [New("last", 1), New("tie", 0), new Legacy(calls), New("first", -1)]).Invoke();
        Assert.Equal(new[] { "first", "tie", "legacy", "last" }, calls);
    }

    [Fact]
    public void DiscoveryCanInsertALifecycleObserverBeforeAHostListener()
    {
        var calls = new List<string>();
        var host = SuperExtensions.Adapt(new Observer("host", 0, calls) { Capabilities = ObserverCapabilities.Lifecycle });
        var root = new Sequence();
        using var dispatcher = new ExtensionDispatchTrackingParticipant(root, false, ExtensionRegistry.ForHost([host]));
        _ = dispatcher.TrackingProfile; // Selected before project discovery.
        var builder = new ExtensionRegistry.Builder([host]);
        builder.AddOwned(new Observer("discovered", -5, calls) { Capabilities = ObserverCapabilities.Lifecycle });
        dispatcher.Initialize(builder.Seal(), Guid.NewGuid(), JobInformation.Empty, null, null);
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(dispatcher);
        invoker.Invoke();
        Assert.Equal(new[] { "discovered", "host", "discovered", "host" }, calls);
    }

    [Fact]
    public void SnapshotsHonorIndependentCapabilitiesAndActivityRules()
    {
        var selected = new Observer("selected", 1)
        {
            Capabilities = ObserverCapabilities.Activities | ObserverCapabilities.Arguments |
                ObserverCapabilities.Hierarchy | ObserverCapabilities.Lifecycle,
        };
        var minimal = new Observer("minimal", 0);
        const string rules = """
            [{"displayName":"Keep","arguments":["Message"],"milestone":"Checked"},
             {"displayName":"Skip","level":"Off"}]
            """;
        var root = new Sequence
        {
            Activities = { new WriteMessage { DisplayName = "Keep", Message = "hello" },
                new WriteMessage { DisplayName = "Skip", Message = "private" } }
        };
        var reader = new DictionarySettingsReader(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.ActivityRules] = rules,
        });
        new WorkflowInvoker(root).UseSuperExtensions(root,
            [SuperExtensions.Adapt(minimal), SuperExtensions.Adapt(selected)], true, reader).Invoke();
        var activity = Assert.Single(selected.Terminal, a => a.DisplayName == "Keep");
        Assert.Equal("Checked", activity.Milestone);
        Assert.Equal(ActivityState.Closed, activity.State);
        Assert.Equal("Closed", activity.RawState);
        Assert.Equal(1, activity.Depth);
        Assert.NotNull(activity.ParentInstanceId);
        Assert.NotNull(activity.Duration);
        Assert.Equal("hello", activity.Arguments["Message"]);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)activity.Arguments).Clear());
        Assert.DoesNotContain(selected.Terminal, a => a.DisplayName == "Skip");
        Assert.Equal(new[] { RunStage.Started, RunStage.Completed }, selected.Lifecycle.Select(item => item.Stage));
        Assert.Equal(RunOutcome.Closed, selected.Lifecycle[^1].Outcome);
        Assert.All(selected.Lifecycle, item => Assert.Same(activity.Run, item.Run));
        Assert.Empty(minimal.Lifecycle);
        Assert.All(minimal.Terminal, item =>
        {
            Assert.Null(item.ParentInstanceId);
            Assert.Null(item.Depth);
            Assert.Empty(item.Arguments);
        });
    }

    [Fact]
    public void FailedRegistrationReleasesOwnedObserver()
    {
        var observer = new Broken();
        var builder = new ExtensionRegistry.Builder([]);
        Assert.Throws<InvalidOperationException>(() => builder.AddOwned(observer));
        Assert.True(observer.Disposed);
        Assert.Empty(builder.Seal());
    }

    private sealed class Broken : IActivityObserver, IDisposable
    {
        public string Name => "broken";
        public int Order => throw new InvalidOperationException();
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private sealed class Observer(string name, int order, List<string>? calls = null) : IActivityObserver, IDisposable
    {
        public string Name => name;
        public int Order => order;
        public ObserverCapabilities Capabilities { get; init; } = ObserverCapabilities.Activities;
        public List<RunObservation> Lifecycle { get; } = new();
        public List<ActivityObservation> Terminal { get; } = new();
        public bool Disposed { get; private set; }
        public void OnRun(RunObservation observation)
        {
            calls?.Add(name);
            Lifecycle.Add(observation);
        }
        public void OnActivityClosed(ActivityObservation activity)
        {
            calls?.Add(name);
            Terminal.Add(activity);
        }
        public void Dispose() => Disposed = true;
    }

    private sealed class Legacy(List<string> calls) : IActivityExtension
    {
        public string Name => "legacy";
        public bool AppliesTo(Activity activity) => true;
        public void OnAfterExecute(ExtensionExecutionContext context) => calls.Add(Name);
    }
}
#pragma warning restore SUPEREXP001
