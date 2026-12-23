using System.Activities;
using System.Activities.Statements;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class WorkflowLoopTests
{
    [Fact]
    public void OneHundredThousandIterationsKeepTheFinalTwoRowsAndLoopClose()
    {
        const int iterations = 100_000;
        const int retained = 5;
        const int byteLimit = 4096;
        int processed = 0;
        string? previous = null, last = null;
        var row = new ProcessRow(context =>
        {
            // Keep just the final two runtime IDs independently of the recorder.
            processed++;
            if (processed == iterations - 1) previous = context.ActivityInstanceId;
            if (processed == iterations) last = context.ActivityInstanceId;
        });
        var loop = new ForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => Enumerable.Range(1, iterations)),
            Body = new ActivityAction<int> { Handler = row }
        };
        var reports = new List<string>();
        var recorder = FlightRecorderExtension.CreateTestProfile(reports.Add, retained, byteLimit);

        new WorkflowInvoker(loop).UseSuperExtensions(loop, [recorder]).Invoke(TimeSpan.FromMinutes(2));

        Assert.Equal(iterations, processed);
        Assert.NotEqual(previous, last);
        string report = Assert.Single(reports);
        Assert.InRange(Encoding.UTF8.GetByteCount(report), 1, byteLimit);
        using var snapshot = JsonDocument.Parse(report);
        var root = snapshot.RootElement;
        Assert.Equal(retained, root.GetProperty("count"u8).GetInt32());
        // Hosts can also deliver the expression that supplies the input sequence.
        Assert.True(root.GetProperty("dropped"u8).GetInt64() >= 2L * iterations + 2 - retained);
        var steps = root.GetProperty("transitions"u8).EnumerateArray().ToArray();
        Assert.Equal(new[] { "Executing", "Closed", "Executing", "Closed", "Closed" },
            steps.Select(step => step.GetProperty("state"u8).GetString()));
        Assert.Equal(new[] { previous, previous, last, last },
            steps.Take(4).Select(step => step.GetProperty("instanceId"u8).GetString()));
        Assert.Equal(loop.Id, steps[^1].GetProperty("definitionId"u8).GetString());
    }

    private sealed class ProcessRow(Action<CodeActivityContext> process) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => process(context);
    }
}
