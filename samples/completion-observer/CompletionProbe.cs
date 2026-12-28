using Super.Extensions;

namespace Super.ContractSample;

internal static class CompletionProbe
{
#pragma warning disable SUPEREXP001
    internal static int Run(TextWriter output, TextWriter error)
    {
        var received = new List<SinkEvent>();
        using var observer = new CompletionObserver { Publish = received.Add };
        observer.OnRun(new RunObservation(new SampleRun(), DateTime.UnixEpoch, 1, RunStage.Completed, RunOutcome.Closed));
        return Report(received, output, error);
    }

    private sealed class SampleRun : IRunContext
    {
        public Guid WorkflowInstanceId => Guid.Parse("12345678-1234-1234-1234-123456789abc");
        public string TraceId => WorkflowInstanceId.ToString("N");
        public Guid? JobId => null;
        public string? ProcessName => null;
        public string? ProcessVersion => null;
        public string? ProjectId => null;
    }
#pragma warning restore SUPEREXP001

    internal static int Report(IReadOnlyList<SinkEvent> received, TextWriter output, TextWriter error)
    {
        if (received is not [{ Name: "Completed" } item])
        {
            error.WriteLine("Expected exactly one Completed event.");
            return 1;
        }

        output.WriteLine($"Received {received.Count} {item.Name} event.");
        return 0;
    }
}
