using System.Activities;
using System.Activities.Statements;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using Super.Extensions;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class DeliveryTests
{
    private const int BudgetSeconds = 1;
    private readonly RobotLog _log = (RobotLog)DispatchProxy.Create<IExecutorRuntime, RobotLog>();

    // The Robot is bound while creating the sender. A different thread may perform delivery.
    private T Activate<T>(Func<T> create)
    {
        using var scope = new RuntimeScope((IExecutorRuntime)_log);
        return create();
    }

    [Theory]
    [InlineData("{0}", "dc.services.visualstudio.com", true)]
    [InlineData("  \" {0} \" ", "dc.services.visualstudio.com", true)]
    [InlineData("InstrumentationKey={0};ApplicationId=123", "dc.services.visualstudio.com", true)]
    [InlineData("InstrumentationKey={0};EndpointSuffix=applicationinsights.us;", "dc.applicationinsights.us", false)]
    [InlineData("InstrumentationKey={0};Location=central;EndpointSuffix=applicationinsights.us", "central.dc.applicationinsights.us", false)]
    [InlineData("  ' InstrumentationKey = {0} ; endpointSUFFIX = applicationinsights.azure.cn ; ' ", "dc.applicationinsights.azure.cn", false)]
    [InlineData("InstrumentationKey={0};IngestionEndpoint=https://ingest.example/;EndpointSuffix=example.org", "ingest.example", false)]
    [InlineData("InstrumentationKey={0};IngestionEndpoint=https://ingest.example", "ingest.example", false)]
    [InlineData("InstrumentationKey={0};IngestionEndpoint=https://ingest.example:8443/base/path", "ingest.example", false)]
    [InlineData("InstrumentationKey={0};IngestionEndpoint=https://ingest.example:8443/base/path/", "ingest.example", false)]
    public void ConnectionChoosesTheSdkDestinationAndWarnsOnceForLegacyIngestion(string format, string host, bool warn)
    {
        var key = Guid.NewGuid().ToString();
        var value = string.Format(format, key);
        using var extension = Activate(() => AppInsights.Create(new AppInsightsSettings { InstrumentationKey = value }));
        var connection = AppInsightsConnection.Parse(value);
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(connection.Value!, null, null, receiver.Transport);
        sender.TrackEvent("one", new Dictionary<string, string>());
        sender.TrackEvent("two", new Dictionary<string, string>());
        sender.Flush();
        Assert.Equal(2, receiver.Events.Count);
        Assert.All(receiver.Events, item => Assert.Equal(key, item.GetProperty("iKey").GetString()));
        Assert.All(receiver.Destinations, uri =>
        {
            Assert.Equal(host, uri.Host);
            Assert.Equal(connection.Endpoint, uri);
        });
        if (warn)
        {
            var message = Assert.Single(_log.Warnings);
            Assert.Contains("Azure portal", message);
            Assert.DoesNotContain(key, message);
        }
        else Assert.Empty(_log.Warnings);
    }

    [Fact]
    public void StandaloneRecordingErrorsAreReturnedToEachJob()
    {
        using var sink = new RecordingSink { OnSend = () => throw new InvalidOperationException("private") };
        using var sender = Activate(() => new TelemetryDelivery(new(), sink, shared: true));
        for (var job = 0; job < 2; job++)
        {
            var failure = sender.TrackAndFlush("Test", new Dictionary<string, string>());
            Assert.Contains("could not record", failure);
            Assert.DoesNotContain("private", failure);
        }
        Assert.Empty(_log.Warnings);
    }

    [Fact]
    public async Task EachStandaloneCallerObservesASharedFlushFailure()
    {
        var caller = new AsyncLocal<string?> { Value = "ambient workflow" };
        var observed = new ConcurrentQueue<string?>();
        using var sink = new RecordingSink
        {
            OnSend = () => observed.Enqueue(caller.Value),
            OnFlush = () => throw new IngestionException(403),
        };
        using var sender = Activate(() => new TelemetryDelivery(new() { FlushTimeoutSeconds = 15 }, sink, shared: true));
        var jobs = Enumerable.Range(0, 4).Select(job => Task.Factory.StartNew(
            () => sender.TrackAndFlush("Test", new Dictionary<string, string>()),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        var results = await Task.WhenAll(jobs).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.All(results, failure => Assert.Contains("HTTP 403", failure));
        Assert.Equal(4, observed.Count);
        Assert.All(observed, Assert.Null);
        Assert.Empty(_log.Warnings);
    }

    [Fact]
    public void BlockedStandaloneFlushCannotConsumeTheFollowingJobsEvents()
    {
        using var release = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        var flushes = 0;
        using var sink = new RecordingSink
        {
            OnFlush = () =>
            {
                if (Interlocked.Increment(ref flushes) == 1) release.Wait(TimeSpan.FromSeconds(15));
                else finished.Set();
            }
        };
        using var sender = new TelemetryDelivery(new() { FlushTimeoutSeconds = 1 }, sink, shared: true);
        try
        {
            Assert.Contains("timed out", sender.TrackAndFlush("First", new Dictionary<string, string>()));
            Assert.Contains("timed out", sender.TrackAndFlush("Second", new Dictionary<string, string>()));
            Assert.Equal("First", Assert.Single(sink.Sent).Name);
        }
        finally { release.Set(); }
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(new[] { "First", "Second" }, sink.Sent.Select(e => e.Name));
    }

    [Fact]
    public async Task ForbiddenResponseLogsOneWarningWithTheStatusCode()
    {
        await RunAgainstEndpointAsync(reject: true);
        Assert.Contains("403", Assert.Single(_log.Warnings));
    }

    [Fact]
    public async Task SilentEndpointCannotHoldTheWorkflowPastTheFlushBudget()
    {
        var elapsed = await RunAgainstEndpointAsync(reject: false);
        Assert.InRange(elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(BudgetSeconds + 1));
        Assert.Contains("timed out", Assert.Single(_log.Warnings), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BlockingRecordCannotHoldTheProducerOrObserveLaterPropertyChanges()
    {
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ambient = new AsyncLocal<string?> { Value = "caller state" };
        var workerContexts = new ConcurrentQueue<string?>();
        using var sink = new RecordingSink
        {
            OnSend = () =>
            {
                workerContexts.Enqueue(ambient.Value);
                started.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(15));
            },
        };
        using var extension = Activate(() => AppInsights.Create(new AppInsightsSettings(), sink));
        var producer = Task.Run(() => extension.TrackCustomEvent("first", null));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await producer.WaitAsync(TimeSpan.FromSeconds(2));
            var value = new List<string> { "original" };
            var data = new Dictionary<string, object> { ["payload"] = value, ["password"] = "private" };
            extension.TrackCustomEvent("snapshot", data);
            value[0] = "later";
            data.Clear();
            for (int i = 1; i < 4096 + 88; i++) extension.TrackCustomEvent($"queued-{i}", null);
            Assert.Equal(88, extension.DroppedEventCount);
            Assert.Contains("full", Assert.Single(_log.Warnings));
            Assert.Empty(sink.Sent);
        }
        finally { release.Set(); }
        extension.Flush();
        Assert.All(workerContexts, Assert.Null);
        Assert.Equal(4097, sink.Sent.Count);
        Assert.Equal("first", sink.Sent[0].Name);
        Assert.Equal("snapshot", sink.Sent[1].Name);
        Assert.Equal("[\"original\"]", sink.Sent[1].Properties["payload"]);
        Assert.False(sink.Sent[1].Properties.ContainsKey("password"));
        Assert.Equal(Enumerable.Range(1, 4095).Select(i => $"queued-{i}"), sink.Sent.Skip(2).Select(e => e.Name));
    }

    [Fact]
    public async Task DisposalWithoutAnEarlierFlushReportsOneFreshDrainTimeout()
    {
        using var release = new ManualResetEventSlim();
        using var sink = new RecordingSink { OnSend = () => release.Wait(TimeSpan.FromSeconds(15)) };
        var extension = Activate(() => AppInsights.Create(
            new AppInsightsSettings { FlushTimeoutSeconds = BudgetSeconds }, sink));
        try
        {
            extension.TrackCustomEvent("one", null);
            extension.Dispose();
            extension.Dispose();
            Assert.Contains("timed out", Assert.Single(_log.Warnings));
            Assert.False(extension.DeliveryCompletion.IsCompleted);
        }
        finally { release.Set(); }
        await extension.DeliveryCompletion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(_log.Warnings);
        Assert.Single(sink.Sent);
    }

    [Fact]
    public async Task ConcurrentFlushCallersBothWaitForTheSameAdmittedEvent()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondWait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var sink = new RecordingSink
        {
            OnFlush = () =>
            {
                entered.SetResult();
                release.Wait(TimeSpan.FromSeconds(10));
            },
        };
        using var extension = AppInsights.Create(new AppInsightsSettings(), sink);
        extension.TrackCustomEvent("one", null);
        var first = Task.Factory.StartNew(extension.Flush, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = Task.Factory.StartNew(() =>
        {
            secondWait.SetResult();
            extension.Flush();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await secondWait.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(100);
            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);
        }
        finally { release.Set(); }
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(sink.Sent);
    }

    [Fact]
    public async Task RootAndDisposalShareOneDeadlineEvenWhenTrackEventBlocks()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sink = new RecordingSink
        {
            OnSend = () =>
            {
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(15));
            },
            OnFlush = () => finished.TrySetResult(),
        };
        var extension = Activate(() => AppInsights.Create(
            new AppInsightsSettings { FlushTimeoutSeconds = BudgetSeconds }, sink));
        var root = new Sequence();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [extension]);
        var workflow = Task.Factory.StartNew(() =>
        {
            using (extension) invoker.Invoke();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await workflow.WaitAsync(TimeSpan.FromMilliseconds(1700));
            Assert.Contains("timed out", Assert.Single(_log.Warnings));
            Assert.False(finished.Task.IsCompleted);
            Assert.False(extension.DeliveryCompletion.IsCompleted);
        }
        finally { release.Set(); }
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await extension.DeliveryCompletion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(sink.Sent);
        Assert.False(sink.Disposed);
    }

    [Fact]
    public void FailingChannelAndRobotLoggerCannotInterruptTheCaller()
    {
        var channel = new RecordingSink
        {
            OnFlush = () => throw new InvalidOperationException("sensitive exception text"),
        };
        using var extension = Activate(() => new AppInsightsActivityExtension(new AppInsightsSettings(), channel));
        _log.ThrowAfterRecording = true;
        extension.TrackCustomEvent("test", null);
        extension.Flush();
        extension.Dispose();
        extension.TrackCustomEvent("after disposal", null);
        Assert.Single(channel.Sent);
        Assert.DoesNotContain("sensitive", Assert.Single(_log.Warnings));
    }

    [Fact]
    public void ThrowingSendDoesNotFaultTrackEventOrPreventLaterDelivery()
    {
        var sends = 0;
        var flushes = 0;
        using var host = Activate(() => new TelemetryHost());
        host.Sink.OnSend = () =>
        {
            if (++sends == 1) throw new InvalidOperationException("sensitive exception text");
        };
        host.Sink.OnFlush = () => Interlocked.Increment(ref flushes);
        host.Run(new Sequence
        {
            Activities =
            {
                new TrackEvent { EventName = "first" },
                new TrackEvent { EventName = "recovered" },
            },
        });
        Assert.DoesNotContain(host.Sink.Sent, item => item.Name == "first");
        Assert.Single(host.Sink.Sent, item => item.Name == "recovered");
        Assert.Equal(1, flushes);
        var warning = Assert.Single(_log.Warnings);
        Assert.Contains("record", warning);
        Assert.DoesNotContain("sensitive", warning);
    }

    [Fact]
    public void DeliveryFailuresGoOnlyToTheActivatingJob()
    {
        using var sink = new RecordingSink { OnFlush = () => throw new InvalidOperationException() };
        using var extension = Activate(() => AppInsights.Create(new AppInsightsSettings(), sink));
        var other = DispatchProxy.Create<IExecutorRuntime, RobotLog>();
        using var scope = new RuntimeScope(other);
        extension.TrackCustomEvent("test", null);
        extension.Flush();
        Assert.Single(_log.Warnings);
        Assert.Empty(((RobotLog)other).Warnings);
    }

    [Fact]
    public void SenderCreatedWithoutARobotCannotLogToALaterRobot()
    {
        using var sink = new RecordingSink { OnFlush = () => throw new InvalidOperationException() };
        using var extension = AppInsights.Create(new AppInsightsSettings(), sink);
        using var scope = new RuntimeScope((IExecutorRuntime)_log);
        extension.TrackCustomEvent("test", null);
        extension.Flush();
        Assert.Empty(_log.Warnings);
    }

    [Fact]
    public void BlockingFlushLeavesThreadPoolWorkersAvailableForHttpContinuations()
    {
        bool? onPool = null;
        using var sink = new RecordingSink { OnFlush = () => onPool = Thread.CurrentThread.IsThreadPoolThread };
        using var extension = AppInsights.Create(new AppInsightsSettings(), sink);
        extension.TrackCustomEvent("test", null);
        extension.Flush();
        Assert.False(onPool);
    }

    [Fact]
    public async Task OverlappingTimeoutsLeaveOnlyOneWorkerAndOneFollowUpBatch()
    {
        using var release = new ManualResetEventSlim();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var channel = new RecordingSink
        {
            OnFlush = () =>
            {
                if (Interlocked.Increment(ref calls) == 1) release.Wait(TimeSpan.FromSeconds(10));
                else finished.TrySetResult();
            },
        };
        using var extension = Activate(() => new AppInsightsActivityExtension(
            new AppInsightsSettings { FlushTimeoutSeconds = BudgetSeconds }, channel));
        try
        {
            extension.TrackCustomEvent("first", null);
            extension.Flush();
            extension.TrackCustomEvent("second", null);
            extension.Flush();
            extension.Dispose();
            Assert.Equal(1, Volatile.Read(ref calls));
            Assert.Equal(2, _log.Warnings.Count);
        }
        finally
        {
            release.Set();
        }
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void UnloadingAPluginFlushesPendingCustomEvents()
    {
        var calls = 0;
        var channel = new RecordingSink { OnFlush = () => Interlocked.Increment(ref calls) };
        using var plugin = Activate(() => new Plugin(channel));
        plugin.Track();
        plugin.Unload();
        Assert.Equal(1, calls);
        Assert.False(channel.Disposed);
    }

    [Fact]
    public void UnloadingAPluginStopsItsOwnedSenderEvenWithNoPendingEvents()
    {
        using var plugin = new Plugin();
        Assert.False(plugin.SenderDisposed);
        plugin.Unload();
        Assert.True(plugin.SenderDisposed);
    }

    [Fact]
    public void RepeatedPluginReloadsReuseTheSameCacheKeyWhileAnotherSenderIsActive()
    {
        using var active = new Plugin();
        string? recycled = null;
        for (var i = 0; i < 8; i++)
        {
            using var plugin = new Plugin();
            Assert.NotEqual(active.CacheKey, plugin.CacheKey);
            recycled ??= plugin.CacheKey;
            Assert.Equal(recycled, plugin.CacheKey);
            plugin.Unload();
            Assert.True(plugin.SenderDisposed);
        }
        Assert.False(active.SenderDisposed);
    }

    [Fact]
    public async Task SharedSdkReleasesTheBatchProcessorAndHttpPolicyAfterUnload()
    {
        var references = LoadAndForgetPlugin();
        for (var attempt = 0; attempt < 20 && references.Any(r => r.IsAlive); attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            if (references.Any(r => r.IsAlive)) await Task.Delay(50);
        }
        Assert.All(references, r => Assert.False(r.IsAlive));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] LoadAndForgetPlugin()
    {
        using var plugin = new Plugin();
        // Coverlet injects its own ProcessExit handler into each instrumented copy of
        // the assembly. Always verify our references, plus the context in ordinary runs.
        var instrumented = typeof(AppInsightsActivityExtension).Assembly.DefinedTypes
            .Any(type => type.Namespace == "Coverlet.Core.Instrumentation.Tracker");
        WeakReference[] references = instrumented
            ? [plugin.Processor, plugin.Diagnostics]
            : [plugin.Processor, plugin.Diagnostics, plugin.Context];
        plugin.Unload();
        return references;
    }

    [Fact]
    public async Task UnloadBoundsTheWaitForTrackingAndFlushesOnlyAfterSendCompletes()
    {
        using var release = new ManualResetEventSlim();
        var tracking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flushed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var channel = new RecordingSink
        {
            OnSend = () =>
            {
                tracking.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(10));
            },
        };
        channel.OnFlush = () => flushed.TrySetResult(channel.Sent.Count);
        using var plugin = Activate(() => new Plugin(channel));
        var track = Task.Factory.StartNew(plugin.Track, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await tracking.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var start = Stopwatch.GetTimestamp();
            plugin.Unload();
            Assert.InRange(Stopwatch.GetElapsedTime(start), TimeSpan.Zero, TimeSpan.FromSeconds(BudgetSeconds + 1));
            Assert.False(flushed.Task.IsCompleted);
            Assert.Contains("timed out", Assert.Single(_log.Warnings));
        }
        finally
        {
            release.Set();
        }
        await track.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, await flushed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        plugin.Track();
        Assert.Single(channel.Sent);
        Assert.Single(_log.Warnings);
    }

    [Fact]
    public void UnloadReportsFinalFlushFailureWithoutExceptionDetails()
    {
        using var channel = new RecordingSink
        {
            OnFlush = () => throw new InvalidOperationException("sensitive exception text"),
        };
        using var plugin = Activate(() => new Plugin(channel));
        plugin.Track();
        plugin.Unload();
        var warning = Assert.Single(_log.Warnings);
        Assert.Contains("telemetry", warning);
        Assert.DoesNotContain("sensitive", warning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnloadReportsATimeoutOnlyOncePerBatch(bool alreadyTimedOut)
    {
        using var release = new ManualResetEventSlim();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var channel = new RecordingSink
        {
            OnFlush = () =>
            {
                Interlocked.Increment(ref calls);
                release.Wait(TimeSpan.FromSeconds(10));
                finished.TrySetResult();
            },
        };
        using var plugin = Activate(() => new Plugin(channel));
        plugin.Track();
        if (alreadyTimedOut) plugin.Flush();
        try
        {
            var start = Stopwatch.GetTimestamp();
            plugin.Unload();
            Assert.InRange(Stopwatch.GetElapsedTime(start), TimeSpan.Zero, TimeSpan.FromSeconds(BudgetSeconds + 1));
            Assert.Contains("timed out", Assert.Single(_log.Warnings));
        }
        finally
        {
            release.Set();
        }
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, calls);
        Assert.Single(_log.Warnings);
    }

    [Fact]
    public async Task UnloadWaitsForAnInFlightSendWithoutIssuingAnotherFlush()
    {
        using var release = new ManualResetEventSlim();
        var calls = 0;
        using var channel = new RecordingSink
        {
            OnFlush = () =>
            {
                Interlocked.Increment(ref calls);
                release.Wait(TimeSpan.FromSeconds(10));
            },
        };
        using var plugin = Activate(() => new Plugin(channel));
        plugin.Track();
        plugin.Flush();
        Assert.Contains("timed out", Assert.Single(_log.Warnings));
        plugin.DisposeClient(); // Explicit cleanup must not start another wait or lose the sender.
        var unload = Task.Factory.StartNew(plugin.Unload, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await plugin.Unloading.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(100);
            Assert.False(unload.IsCompleted);
        }
        finally
        {
            release.Set();
        }
        await unload.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, calls);
        Assert.Single(_log.Warnings);
    }

    // Exercise the real Unloading handler without shutting down the test runner's copy.
    private sealed class Plugin : IDisposable
    {
        private readonly AssemblyLoadContext _context = new("appinsights-test", isCollectible: true);
        private readonly IDisposable _instance;
        public TaskCompletionSource Unloading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Plugin(RecordingSink? sink = null)
        {
            _context.Unloading += _ => Unloading.TrySetResult();
            var assembly = _context.LoadFromAssemblyPath(typeof(AppInsightsActivityExtension).Assembly.Location);
            var type = assembly.GetType(typeof(AppInsightsActivityExtension).FullName!, throwOnError: true)!;
            var settingsType = assembly.GetType(typeof(AppInsightsSettings).FullName!, throwOnError: true)!;
            var settings = Activator.CreateInstance(settingsType);
            settingsType.GetProperty(nameof(AppInsightsSettings.InstrumentationKey))!.SetValue(settings, Guid.Empty.ToString());
            settingsType.GetProperty(nameof(AppInsightsSettings.FlushTimeoutSeconds))!.SetValue(settings, BudgetSeconds);
            // Instantiate the test adapter in the same collectible context as its interface.
            // Only framework delegates cross the boundary.
            object? proxy = null;
            if (sink != null)
            {
                var testAssembly = _context.LoadFromAssemblyPath(typeof(DeliveryTests).Assembly.Location);
                var proxyType = testAssembly.GetType(typeof(SinkProxy).FullName!, throwOnError: true)!;
                Action<string, IReadOnlyDictionary<string, string>> track = sink.TrackEvent;
                proxy = Activator.CreateInstance(proxyType, track, (Action)sink.Flush);
            }
            _instance = (IDisposable)Activator.CreateInstance(type, settings, proxy)!;
        }

        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
        private object Delivery => _instance.GetType().GetField("_delivery", Fields)!.GetValue(_instance)!;
        private object Sender => Delivery.GetType().GetField("_client", Fields)!.GetValue(Delivery)!;
        public WeakReference Processor => new(Delivery.GetType().GetField("_registration", Fields)!.GetValue(Delivery));
        public WeakReference Diagnostics => new(Sender.GetType().GetField("_diagnostics", Fields)!.GetValue(Sender));
        public WeakReference Context => new(_context);
        public string CacheKey => (string)Sender.GetType().GetField("_cacheKey", Fields)!.GetValue(Sender)!;
        public bool SenderDisposed => (int)Sender.GetType().GetField("_disposed", Fields)!.GetValue(Sender)! == 1;

        public void Track() => _instance.GetType().GetMethod(nameof(AppInsightsActivityExtension.TrackCustomEvent),
            [typeof(string), typeof(IDictionary<string, object>)])!.Invoke(_instance, ["before unload", null]);
        public void Flush() => _instance.GetType().GetMethod("Flush")!.Invoke(_instance, null);
        public void DisposeClient() => _instance.Dispose();
        public void Unload() => _context.Unload();
        public void Dispose()
        {
            DisposeClient();
            Unload();
        }
    }

    public sealed class SinkProxy(Action<string, IReadOnlyDictionary<string, string>> track, Action flush) : IAppInsightsEventSink
    {
        public void TrackEvent(string name, IReadOnlyDictionary<string, string> properties) => track(name, properties);
        public void Flush() => flush();
    }

    private async Task<TimeSpan> RunAgainstEndpointAsync(bool reject)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var extension = Activate(() => AppInsights.Create(new AppInsightsSettings
        {
            InstrumentationKey = $"InstrumentationKey={Guid.Empty};IngestionEndpoint=http://{listener.LocalEndpoint}/",
            FlushTimeoutSeconds = BudgetSeconds,
        }));

        // Emit exactly one event. The SDK's initial background dequeue and the root's
        // explicit flush can race, but only one can take that event for the single POST.
        var root = new Sequence();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [extension]);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var workflow = Task.Factory.StartNew(() =>
        {
            var start = Stopwatch.GetTimestamp();
            invoker.Invoke();
            return Stopwatch.GetElapsedTime(start);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        // Keep the connection open through root completion. Disposal releases a stalled SDK send
        // even if the workflow regresses to waiting for the SDK's full network timeout.
        using var client = await listener.AcceptTcpClientAsync(deadline.Token);
        using var stream = client.GetStream();
        await ReadPostAsync(stream, deadline.Token);
        if (reject)
        {
            await stream.WriteAsync("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(),
                deadline.Token);
        }
        return await workflow.WaitAsync(deadline.Token);
    }

    internal static async Task<byte[]> ReadPostAsync(NetworkStream stream, CancellationToken token)
    {
        // Drain the entire POST before replying. Latin-1 maps each byte of the compressed body to one char.
        using var reader = new StreamReader(stream, Encoding.Latin1, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        Assert.StartsWith("POST ", await reader.ReadLineAsync(token));
        var length = 0;
        while (await reader.ReadLineAsync(token) is { Length: > 0 } header)
        {
            if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                length = int.Parse(header.AsSpan("Content-Length:".Length));
        }
        Assert.InRange(length, 1, 1024 * 1024);
        var body = new char[length];
        Assert.Equal(length, await reader.ReadBlockAsync(body, token));
        return Encoding.Latin1.GetBytes(body);
    }

    public class RobotLog : DispatchProxy
    {
        public ConcurrentQueue<string> Warnings { get; } = new();
        public bool ThrowAfterRecording { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IExecutorRuntime.HasFeature))
                return args is [string key] && key == ExecutorFeatureKeys.LogMessage;
            if (targetMethod?.Name == nameof(IExecutorRuntime.LogMessage)
                && args is [LogMessage { EventType: TraceEventType.Warning } message])
            {
                Warnings.Enqueue(message.Message);
                if (ThrowAfterRecording) throw new InvalidOperationException("Logger unavailable");
            }
            return null;
        }
    }
}
