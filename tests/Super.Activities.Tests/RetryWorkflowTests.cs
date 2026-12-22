using System.Activities;
using System.Activities.XamlIntegration;
using System.Xml.Linq;
using Xunit;

namespace Super.Activities.Tests;

public sealed class RetryWorkflowTests
{
    private static readonly XNamespace Wf = "http://schemas.microsoft.com/netfx/2009/xaml/activities";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Super = "clr-namespace:Super.Activities;assembly=Super.Activities";

    [Fact]
    public void RobotFixtureExecutesBothRetryScopes()
    {
        var fixture = Load("Main");
        // The Robot version measures elapsed time. Only shorten the waits for CI.
        foreach (var scope in fixture.Descendants(Super + "RetryWithBackoff"))
            scope.SetAttributeValue("InitialDelay", "00:00:00.001");
        var output = Run(fixture);
        Assert.Equal(Enumerable.Range(1, 6).Select(i => $"Exponential attempt {i}")
            .Append("Retry checks passed"), output);
    }

    [Fact]
    public void StopSignalInTheParallelBranchCancelsTheWait()
    {
        var fixture = Load("OrchestratorStop");
        // Only a connected Robot can receive the actual signal. Return true at
        // the first check while the other branch is waiting for its second attempt.
        var check = fixture.Descendants(XName.Get("ShouldStop", "http://schemas.uipath.com/workflow/activities")).Single();
        check.ReplaceWith(new XElement(Wf + "Assign", new XAttribute(X + "TypeArguments", "x:Boolean"),
            new XAttribute("To", check.Attribute("Result")!.Value), new XAttribute("Value", "True")));
        Assert.Equal(["Stop check attempt 1", "Final attempt count 1"], Run(fixture));
    }

    private static XDocument Load(string name) =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Retry", name + ".xaml"));

    private static string[] Run(XDocument fixture)
    {
        using var reader = fixture.CreateReader();
        var root = ActivityXamlServices.Load(reader, new ActivityXamlServicesSettings { CompileExpressions = true });
        using var output = new StringWriter();
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(output);
        invoker.Invoke(TimeSpan.FromSeconds(15));
        return output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }
}
