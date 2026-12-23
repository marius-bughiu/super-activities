using System.Diagnostics;
using System.Text.Json;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>Sends a sample job to an official OpenTelemetry Collector and reads what it understood.</summary>
public sealed class CollectorTests
{
    // The service writes each batch as one line of JSON.
    private const string Output = "SUPER_COLLECTOR_OUTPUT", Port = "SUPER_COLLECTOR_PORT";

    [IntegrationFact(Output)]
    public void TheOfficialCollectorReceivesTheWholeTrace()
    {
        using var job = new TestJob("http://127.0.0.1:" + Environment.GetEnvironmentVariable(Port));
        TraceTests.AssertSampleJob(job, expected =>
        {
            // The collector flushes its file shortly after it answers.
            for (var time = Stopwatch.StartNew(); ; Thread.Sleep(100))
            {
                var spans = Read().Where(span => span.TraceId == job.Id.ToString("N")).ToArray();
                if (spans.Length >= expected || time.Elapsed > TestJob.Limit) return spans;
            }
        });
    }

    private static IEnumerable<ReceivedSpan> Read()
    {
        using var file = new StreamReader(new FileStream(Environment.GetEnvironmentVariable(Output)!,
            FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        var lines = file.ReadToEnd().Split('\n');
        // The last line is empty or still being written.
        foreach (var line in lines[..^1])
        {
            using var json = JsonDocument.Parse(line);
            foreach (var span in ReceivedSpan.Read(OtlpMessage.Decode("ExportTraceServiceRequest", json.RootElement)))
                yield return span;
        }
    }
}
