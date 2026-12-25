using System.Diagnostics;
using System.Runtime.Loader;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class SinkProcessTests
{
    [Theory]
    [InlineData("--flush")]
    [InlineData("--exit")]
    public async Task AColdSinkCanDrainWithTheOnlyPoolThreadOccupied(string mode)
    {
        Assert.Equal(["one", "disposed"], await RunChild(mode));
    }

    [Theory]
    [InlineData("--multi-return", 0)]
    [InlineData("--multi-exit", 17)]
    [InlineData("--host-first", 0)]
    public async Task ProcessExitDrainsHealthySinksAndSharesOneWindowAcrossContexts(string mode, int code)
    {
        var lines = await RunChild(mode, code);
        Assert.Single(lines, line => line == "one");
        Assert.Single(lines, line => line == "disposed");
        Assert.Single(lines, line => line == "plugin");
        Assert.Single(lines, line => line == "plugin-disposed");
        Assert.Single(lines, line => line == "short");
        Assert.Single(lines, line => line == "long");
        // Measure in the child, excluding CLR startup and the parent's scheduling latency.
        // A shared 1.5 s window leaves ample margin below the serial 2.5 s regression.
        var elapsed = Assert.Single(lines, line => line.StartsWith("elapsed="));
        Assert.InRange(long.Parse(elapsed["elapsed=".Length..]), 1400, 2200);
    }

    private static Task<string[]> RunChild(string mode, int expectedCode = 0) => RunChild([mode], null, expectedCode);

    /// <summary>Run this assembly in another process and return its output lines.</summary>
    internal static async Task<string[]> RunChild(string[] arguments, string? input, int expectedCode = 0)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            ArgumentList = { typeof(SinkProcessTests).Assembly.Location },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardInput = input != null,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // A minimum in runtimeconfig.json cannot be changed. The tests have one, but this process sets its own.
        start.Environment["DOTNET_ThreadPool_ForceMinWorkerThreads"] = "0";
        using var process = Process.Start(start)!;
        if (input != null)
        {
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
        }
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(guard.Token);
            await process.WaitForExitAsync(guard.Token);
            Assert.Equal(expectedCode, process.ExitCode);
            return (await output).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    // Run in a child so neither the constrained pool nor process shutdown affects xUnit.
    // In exit mode the only pool worker stays occupied until the process actually ends.
    public static int Main(string[] args)
    {
        if (args is ["--executor", ..]) return SeparateProcessTests.Run(args[1..]).GetAwaiter().GetResult();
        if (args is ["--multi-return" or "--multi-exit" or "--host-first"]) return RunMultipleContexts(args[0]);
        if (args is not ["--flush" or "--exit"]) return 1;
        ThreadPool.GetMinThreads(out _, out int minIo);
        ThreadPool.GetMaxThreads(out _, out int maxIo);
        if (!ThreadPool.SetMinThreads(1, minIo) || !ThreadPool.SetMaxThreads(1, maxIo)) return 2;
        var sender = new SinkPipeline(new Sink(), new() { BatchDelay = TimeSpan.FromSeconds(30) });
        var done = new ManualResetEventSlim();
        bool success = false;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            success = sender.TryEnqueue(new("one"));
            if (args[0] == "--flush")
            {
                success &= sender.Flush();
                sender.Dispose();
                success &= sender.Completion.IsCompleted;
            }
            done.Set();
            if (args[0] == "--exit") Thread.Sleep(TimeSpan.FromSeconds(10));
        });
        return done.Wait(TimeSpan.FromSeconds(15)) && success ? 0 : 3;
    }

    private static int RunMultipleContexts(string mode)
    {
        // The default context can be initialized before or after a host creates plugins.
        if (mode == "--host-first") _ = AssemblyLoadContext.Default;
        var first = new AssemblyLoadContext("short", isCollectible: true);
        var second = new AssemblyLoadContext("long", isCollectible: true);
        static SinkPipeline Pipeline(ISink sink, int timeout) => new(sink, new()
        {
            BatchDelay = TimeSpan.FromSeconds(30),
            DrainTimeout = TimeSpan.FromMilliseconds(timeout),
        });
        static ValueTask Block(IReadOnlyList<SinkEvent> items, CancellationToken _)
        {
            Console.WriteLine(items.Single().Name);
            return new ValueTask(Task.Delay(10000));
        }

        var healthy = Pipeline(new Sink(), 1500);
        var plugin = Pipeline(SinkPipelineTests.InPlugin(second, (items, _) =>
        {
            Console.WriteLine(items.Single().Name);
            return ValueTask.CompletedTask;
        }, () => Console.WriteLine("plugin-disposed")), 1500);
        var shortWait = Pipeline(SinkPipelineTests.InPlugin(first, Block), 1000);
        var longWait = Pipeline(SinkPipelineTests.InPlugin(second, Block), 1500);
        if (!healthy.TryEnqueue(new("one")) || !plugin.TryEnqueue(new("plugin")) ||
            !shortWait.TryEnqueue(new("short")) || !longWait.TryEnqueue(new("long"))) return 4;

        long start = Environment.TickCount64;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            Console.WriteLine($"elapsed={Environment.TickCount64 - start}");
            GC.KeepAlive(first);
            GC.KeepAlive(second);
        };
        if (mode == "--multi-exit") Environment.Exit(17);
        return 0;
    }

    private sealed class Sink : ISink, IDisposable
    {
        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            Console.WriteLine(batch.Single().Name);
            return ValueTask.CompletedTask;
        }

        public void Dispose() => Console.WriteLine("disposed");
    }
}
