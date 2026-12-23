using System.Activities.Statements;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;
using UiPath.Core.Activities;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>A test of standard output, which is a destination on Linux. macOS behaves the same except for the size of a whole write.</summary>
internal sealed class StandardOutputFactAttribute : FactAttribute
{
    public StandardOutputFactAttribute() =>
        Skip = OperatingSystem.IsWindows() ? "Security events never go to standard output on Windows." : null;
}

public sealed class SecurityOutputTests
{
    // The system never mixes writes of up to this size on one pipe.
    private static readonly int Whole = OperatingSystem.IsMacOS() ? 512 : 4096;

    private static int Descriptor(AnonymousPipeServerStream pipe) => (int)pipe.ClientSafePipeHandle.DangerousGetHandle();

    private static void Write(ISink sink, params string[] records) => Assert.True(sink.ExportAsync([.. records.Select(record =>
        new SinkEvent("Synthetic", new Dictionary<string, string> { ["Record"] = record, ["Other"] = "private-marker" }))], default).IsCompletedSuccessfully);

    private static string Example() => JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "examples", "activity.json")))!.ToJsonString();

    [StandardOutputFact]
    public void EachRecordIsOneLine()
    {
        using var pipe = new AnonymousPipeServerStream(PipeDirection.In);
        Write(new SecurityOutputSink(Descriptor(pipe)), Example(), """{"percent":"100%"}""");
        pipe.DisposeLocalCopyOfClientHandle();
        Assert.Equal(Example() + "\n" + """{"percent":"100%"}""" + "\n", new StreamReader(pipe).ReadToEnd());
    }

    // Every executor in a container has the same pipe and no lock that all of them share.
    [StandardOutputFact]
    public async Task ExecutorsThatShareAPipeNeverMixTheirLines()
    {
        const int executors = 8, records = 500;
        using var pipe = new AnonymousPipeServerStream(PipeDirection.In);
        int descriptor = Descriptor(pipe);
        var lines = Task.Run(() => new StreamReader(pipe).ReadToEnd().Split('\n'));
        await Task.WhenAll(Enumerable.Range(0, executors).Select(executor => Task.Factory.StartNew(() =>
        {
            var sink = new SecurityOutputSink(descriptor, Whole);
            for (int i = 0; i < records; i++)
            {
                // The last lines have the largest size that stays whole.
                string start = $$"""{"executor":{{executor}},"i":{{i}},"text":""" + '"';
                Write(sink, start + new string('a', Math.Min(9 * i, Whole - 3 - start.Length)) + "\"}");
            }
        }, TaskCreationOptions.LongRunning)));
        pipe.DisposeLocalCopyOfClientHandle();

        var written = await lines.WaitAsync(Limit);
        Assert.Equal("", written[^1]);
        var ends = written[..^1].Select(line => JsonSerializer.Deserialize<JsonElement>(line))
            .Select(line => (line.GetProperty("executor"u8).GetInt32(), line.GetProperty("i"u8).GetInt32()));
        Assert.Equal(from executor in Enumerable.Range(0, executors) from i in Enumerable.Range(0, records) select (executor, i), ends.Order());
    }

    [StandardOutputFact]
    public void ALongRecordIsShortenedToALineThatStaysWhole()
    {
        var record = JsonNode.Parse(Example())!.AsObject();
        for (int i = 0; i < 16; i++) record[TelemetryConventions.ArgumentPrefix + "Input" + i] = new string('é', 256);
        using var pipe = new AnonymousPipeServerStream(PipeDirection.In);
        Write(new SecurityOutputSink(Descriptor(pipe)), record.ToJsonString());
        pipe.DisposeLocalCopyOfClientHandle();
        string line = new StreamReader(pipe).ReadToEnd();
        Assert.InRange(Encoding.UTF8.GetByteCount(line), 1, 4096);
        Assert.Equal(line.Length - 1, line.IndexOf('\n'));
        Assert.True(Validate(line).GetProperty(SecurityRecord.OmittedFields).GetInt32() > 0);
        Assert.Equal((string?)record[Security + "id"], Validate(line).Text(Security + "id"));
    }

    [StandardOutputFact]
    public void AClosedPipeIsAFailureAndACancellationWritesNothing()
    {
        var pipe = new AnonymousPipeServerStream(PipeDirection.In);
        // Keep the writing end open. Its number could otherwise belong to another file.
        using var writer = pipe.ClientSafePipeHandle;
        var sink = new SecurityOutputSink(Descriptor(pipe));
        Assert.Throws<OperationCanceledException>(() =>
            { _ = sink.ExportAsync([new SinkEvent("Synthetic", new Dictionary<string, string> { ["Record"] = Example() })], new CancellationToken(true)); });
        Write(sink, "{}");
        Assert.Equal((byte)'{', pipe.ReadByte());
        pipe.Dispose();
        Assert.Throws<IOException>(() => Write(sink, Example()));
    }

    // A socket that does not wait accepts only the start of a long line, as a full disk does.
    [StandardOutputFact]
    public void ATornLineEndsBeforeTheNextRecord()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var output = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen();
            output.Connect(new UnixDomainSocketEndPoint(path));
        }
        finally { File.Delete(path); }
        using var collector = listener.Accept();
        output.Blocking = false;
        var sink = new SecurityOutputSink((int)output.Handle, int.MaxValue);
        string first = $$"""{"n":"{{new string('a', 8 << 20)}}"}""";
        Assert.Throws<IOException>(() => Write(sink, first));

        var received = new List<byte>();
        void Receive()
        {
            var buffer = new byte[1 << 16];
            while (collector.Poll(100_000, SelectMode.SelectRead) && collector.Receive(buffer) is > 0 and var count) received.AddRange(buffer[..count]);
        }
        Receive();
        Assert.InRange(received.Count, 1, first.Length - 1);
        Write(sink, "{}", Example());
        Receive();
        var lines = Encoding.UTF8.GetString([.. received]).Split('\n');
        Assert.StartsWith(lines[0], first);
        Assert.Equal(["{}", Example(), ""], lines[1..]);
    }

    // The system call cannot be canceled. The job must end although nobody reads the pipe.
    [StandardOutputFact]
    public async Task AReaderThatStopsDelaysTheJobOnlyBriefly()
    {
        var pipe = new AnonymousPipeServerStream(PipeDirection.In);
        using var writer = pipe.ClientSafePipeHandle;
        SinkPipeline? pipeline = null;
        var options = new SinkOptions { DiagnosticName = "SecurityOutput", BatchSize = 1, DrainTimeout = TimeSpan.FromMilliseconds(50) };
        int descriptor = Descriptor(pipe);
        var forwarder = new SecurityEventForwarder(new SecuritySettings
        {
            Enabled = true, Destinations = [new(() => pipeline = new SinkPipeline(new SecurityOutputSink(descriptor), options))]
        });
        var root = new Sequence();
        for (int i = 0; i < 300; i++) root.Activities.Add(new GetRobotCredential());
        Assert.Null(SecurityTestData.Run(root, [forwarder]));
        Assert.False(pipeline!.Completion.IsCompleted);
        pipe.Dispose();
        await pipeline.Completion.WaitAsync(Limit);
        Assert.True(pipeline.FailedCount > 0);
    }

    // Another process sees what a container's log collector would see, and the PID that an EDR would record.
    [Fact]
    public async Task AnExecutorWritesRunsToItsOutputAndIdentifiesItself()
    {
        var folder = SecurityFileTests.TemporaryFolder();
        try
        {
            using var executor = Process.Start(new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                ArgumentList = { typeof(SecurityOutputTests).Assembly.Location, folder.FullName },
                UseShellExecute = false,
                RedirectStandardOutput = true
            })!;
            // Windows can no longer tell the time after the last handle to an ended process is closed.
            var created = executor.StartTime.ToUniversalTime();
            string output = await executor.StandardOutput.ReadToEndAsync().WaitAsync(4 * Limit);
            await executor.WaitForExitAsync().WaitAsync(Limit);
            Assert.Equal(0, executor.ExitCode);

            string[] file = File.ReadAllLines(Assert.Single(folder.GetFiles()).FullName);
            var records = file.Select(Validate).ToArray();
            Assert.Equal(["run.started", "credential.read", "run.completed"], records.Select(record => record.Kind()));
            Assert.All(records, record =>
            {
                Assert.Equal(executor.Id, record.GetProperty(SecurityRecord.ExecutorPid).GetInt32());
                var time = DateTime.FromFileTimeUtc(long.Parse(record.Text(SecurityRecord.ExecutorFileTime)!));
                Assert.Equal(time.ToString("O"), record.Text(SecurityRecord.ExecutorCreated));
                // Only Windows stores this time. Other systems calculate it in each process that asks.
                Assert.InRange((time - created).Duration(), TimeSpan.Zero, OperatingSystem.IsWindows() ? TimeSpan.Zero : TimeSpan.FromSeconds(1));
            });
            // Without the option for all events, only runs and tests go to the output.
            Assert.Equal(OperatingSystem.IsWindows() ? "" : file[0] + "\n" + file[2] + "\n", output);
        }
        finally { folder.Delete(recursive: true); }
    }

    public static int Main(string[] args)
    {
        using var job = new RobotJob();
        RobotJob.Set("FILE_DIRECTORY", args[0]);
        RobotJob.Set("STANDARD_OUTPUT_ENABLED", "true");
        return job.Run(new Sequence
        {
            Activities = { new SuperInitialize { AdditionalEvents = WorkflowEvents.Lifecycle }, new GetRobotCredential() }
        }) == null ? 0 : 1;
    }
}
