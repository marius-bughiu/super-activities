using System.Activities;
using System.Xml.Linq;
using Xunit;

namespace Super.Activities.Tests;

public sealed class RetryWorkflowTests
{
    private static readonly XNamespace Super = "clr-namespace:Super.Activities;assembly=Super.Activities";

    [Fact]
    public void RobotFixtureExecutesBothRetryScopes()
    {
        var fixture = XDocument.Parse(WorkflowFile.Read("Retry/Main.xaml"));
        // The Robot version measures elapsed time. Only shorten the waits for CI.
        foreach (var scope in fixture.Descendants(Super + "RetryWithBackoff"))
            scope.SetAttributeValue("InitialDelay", "00:00:00.001");
        var output = Run(fixture);
        Assert.Equal(Enumerable.Range(1, 6).Select(i => $"Exponential attempt {i}")
            .Append("Retry checks passed"), output);
    }

    [Fact]
    public void StopSignalInTheParallelBranchCancelsTheWait() =>
        Assert.Equal(["Stop check attempt 1", "Final attempt count 1"],
            Run(WorkflowFile.StopAtFirstCheck("Retry/OrchestratorStop.xaml")));

    private static string[] Run(XDocument fixture)
    {
        using var output = new StringWriter();
        var invoker = new WorkflowInvoker(WorkflowFile.Compile(fixture));
        invoker.Extensions.Add(output);
        invoker.Invoke(TimeSpan.FromSeconds(15));
        return output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }
}
