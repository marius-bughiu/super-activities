using System.Activities;
using System.Activities.Statements;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Microsoft.ApplicationInsights.Extensibility;
using Super.Extensions;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class DeliveryTests : IDisposable
{
    private const int BudgetSeconds = 1;
    private readonly IExecutorRuntime? _previousHost = SuperRuntime.Host;
    private readonly RobotLog _log;

    public DeliveryTests()
    {
        SuperExtensions.Clear();
        SuperRuntime.Host = DispatchProxy.Create<IExecutorRuntime, RobotLog>();
        _log = (RobotLog)SuperRuntime.Host;
    }

    public void Dispose()
    {
        SuperRuntime.Host = _previousHost;
        SuperExtensions.Clear();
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
    public void FailingChannelAndRobotLoggerCannotInterruptTheCaller()
    {
        var channel = new StubTelemetryChannel
        {
            OnFlush = () => throw new InvalidOperationException("sensitive exception text"),
        };
        using var configuration = Configuration(channel);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), configuration);
        _log.ThrowAfterRecording = true;
        extension.TrackCustomEvent("test", null);
        extension.Flush();
        extension.Dispose();
        extension.TrackCustomEvent("after disposal", null);
        Assert.Single(channel.Sent);
        Assert.DoesNotContain("sensitive", Assert.Single(_log.Warnings));
    }

    [Fact]
    public async Task OverlappingTimeoutsLeaveOnlyOneWorkerAndOneFollowUpBatch()
    {
        using var release = new ManualResetEventSlim();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var channel = new StubTelemetryChannel
        {
            OnFlush = () =>
            {
                if (Interlocked.Increment(ref calls) == 1) release.Wait(TimeSpan.FromSeconds(10));
                else finished.TrySetResult();
            },
        };
        using var configuration = Configuration(channel);
        using var extension = new AppInsightsActivityExtension(
            new AppInsightsSettings { FlushTimeoutSeconds = BudgetSeconds }, configuration);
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
        // Exercise the real Unloading handler without shutting down the test runner's copy.
        var loadContext = new AssemblyLoadContext("appinsights-test", isCollectible: true);
        var assembly = loadContext.LoadFromAssemblyPath(typeof(AppInsightsActivityExtension).Assembly.Location);
        var type = assembly.GetType(typeof(AppInsightsActivityExtension).FullName!, throwOnError: true)!;
        var settings = Activator.CreateInstance(assembly.GetType(typeof(AppInsightsSettings).FullName!)!);
        var calls = 0;
        using var configuration = Configuration(new StubTelemetryChannel { OnFlush = () => Interlocked.Increment(ref calls) });
        using var plugin = (IDisposable)Activator.CreateInstance(type, settings, configuration)!;
        var track = type.GetMethod(nameof(AppInsightsActivityExtension.TrackCustomEvent),
            [typeof(string), typeof(IDictionary<string, object>)])!;
        track.Invoke(plugin, ["before unload", null]);
        Assert.Equal(0, calls);
        loadContext.Unload();
        Assert.Equal(1, calls);
    }

    private static TelemetryConfiguration Configuration(StubTelemetryChannel channel) => new()
    {
        ConnectionString = $"InstrumentationKey={Guid.Empty}",
        TelemetryChannel = channel,
    };

    private static async Task<TimeSpan> RunAgainstEndpointAsync(bool reject)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var extension = AppInsights.Register(new AppInsightsSettings
        {
            InstrumentationKey = $"InstrumentationKey={Guid.Empty};IngestionEndpoint=http://{listener.LocalEndpoint}/",
            FlushTimeoutSeconds = BudgetSeconds,
        });

        var root = new Sequence { Activities = { new Sequence() } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root);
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

    private static async Task ReadPostAsync(NetworkStream stream, CancellationToken token)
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
        Assert.InRange(length, 1, 64 * 1024);
        Assert.Equal(length, await reader.ReadBlockAsync(new char[length], token));
    }

    public class RobotLog : DispatchProxy
    {
        public ConcurrentQueue<string> Warnings { get; } = new();
        public bool ThrowAfterRecording { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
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
