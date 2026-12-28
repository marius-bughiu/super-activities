using System.Activities;
using System.Activities.Statements;
using Super.Extensions;
using Xunit;

// Console.Out is process-wide. Keep the capture isolated from other tests.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace SampleCompany.Observer.Tests;

public sealed class StepCounterTests
{
    [Fact]
    public void HostSuppliedObserverCountsOneChildAndExcludesTheRoot()
    {
        var observer = new StepCounter();
        var root = new Sequence { Activities = { new Sequence() } };
#pragma warning disable SUPEREXP001
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [SuperExtensions.Adapt(observer)]);
#pragma warning restore SUPEREXP001
        Assert.Equal("Completed steps 1" + Environment.NewLine, Run(invoker));
        Assert.Equal(1, observer.CompletedSteps);
    }

    [Theory]
    [InlineData(true, WorkflowEvents.Lifecycle)]
    [InlineData(true, WorkflowEvents.None)]
    [InlineData(false, WorkflowEvents.Lifecycle)]
    public void DiscoveryNeedsADirectDependencyAndReportingNeedsLifecycle(bool declared, WorkflowEvents events)
    {
        var project = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(project.FullName, "project.json"), declared
                ? """{"dependencies":{"SampleCompany.Observer":"[1.0.0]"}}"""
                : """{"dependencies":{}}""");
            var executor = FakeExecutor.ForProject(project.FullName);
            var root = new Sequence
            {
                Activities = { new SuperInitialize { AdditionalEvents = events }, new Sequence() }
            };
            var invoker = new WorkflowInvoker(root);
            invoker.Extensions.Add(executor);
            var output = Run(invoker);

            var inventory = Assert.Single(executor.Messages, line => line.Contains("extension inventory"));
            Assert.Equal(declared, inventory.Contains(typeof(StepCounter).FullName!));
            // Both Super Initialize and the inner sequence close before the run ends.
            if (declared && events == WorkflowEvents.Lifecycle)
                Assert.Equal("Completed steps 2" + Environment.NewLine, output);
            else
                Assert.Empty(output);
        }
        finally
        {
            project.Delete(recursive: true);
        }
    }

    private static string Run(WorkflowInvoker invoker)
    {
        using var output = new StringWriter();
        var previous = Console.Out;
        try
        {
            Console.SetOut(output);
            invoker.Invoke(TimeSpan.FromSeconds(10));
            return output.ToString();
        }
        finally
        {
            Console.SetOut(previous);
        }
    }
}
