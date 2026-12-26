using System.Activities;
using System.Diagnostics;
using System.Text.Json;
using UiPath.Core.Activities;
using Xunit;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>Sends sample jobs to an official OpenTelemetry Collector and reads what it understood.</summary>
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
                var spans = Read("resourceSpans", "ExportTraceServiceRequest").SelectMany(ReceivedSpan.Read)
                    .Where(span => span.TraceId == job.Id.ToString("N")).ToArray();
                if (spans.Length >= expected || time.Elapsed > TestJob.Limit) return spans;
            }
        });
    }

    [IntegrationFact(Output)]
    public void TheOfficialCollectorReceivesAMessageWithItsSpan()
    {
        using var job = new TestJob("http://127.0.0.1:" + Environment.GetEnvironmentVariable(Port));
        job.Settings[OpenTelemetrySettingKeys.Logs] = true;
        job.Run(TestJob.Workflow(new LogMessage { DisplayName = "Count", Level = LogLevel.Warn, Message = new InArgument<object>(_ => "Read 3 rows") }));
        for (var time = Stopwatch.StartNew(); ; Thread.Sleep(100))
        {
            var log = Read("resourceLogs", "ExportLogsServiceRequest").SelectMany(ReceivedLog.Read)
                .SingleOrDefault(log => log.TraceId == job.Id.ToString("N"));
            var span = Read("resourceSpans", "ExportTraceServiceRequest").SelectMany(ReceivedSpan.Read)
                .SingleOrDefault(span => span.TraceId == job.Id.ToString("N") && span.Name == "Count");
            if (time.Elapsed < TestJob.Limit && (log == null || span == null)) continue;
            Assert.Equal((span!.Id, "Read 3 rows", 13, "Warn", 1u), (log!.SpanId, log.Text, log.Severity, log.Level, log.Flags));
            Assert.Equal(span.Resource, log.Resource);
            return;
        }
    }

    private static IEnumerable<OtlpMessage> Read(string signal, string request)
    {
        using var file = new StreamReader(new FileStream(Environment.GetEnvironmentVariable(Output)!,
            FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        var lines = file.ReadToEnd().Split('\n');
        // The last line is empty or still being written.
        foreach (var line in lines[..^1])
        {
            using var json = JsonDocument.Parse(line);
            // Both signals share the file.
            if (json.RootElement.TryGetProperty(signal, out _)) yield return OtlpMessage.Decode(request, json.RootElement);
        }
    }
}
