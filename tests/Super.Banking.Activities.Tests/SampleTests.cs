using System.Activities;
using Xunit;

namespace Super.Banking.Activities.Tests;

/// <summary>Runs the workflow in samples/bank-statement as its README describes.</summary>
public sealed class SampleTests
{
    [Theory]
    [InlineData("statement.xml")]
    [InlineData("statement.sta")]
    public void FindsThePayment(string file)
    {
        string sample = Path.Combine(AppContext.BaseDirectory, "Sample");
        var workflow = WorkflowFile.Compile(File.ReadAllText(Path.Combine(sample, "CheckStatement.xaml")));
        var outputs = WorkflowInvoker.Invoke(workflow, new Dictionary<string, object> { ["in_StatementFile"] = Path.Combine(sample, file), ["in_Reference"] = "INV-2026-001" });
        Assert.Equal((1250.00m, 1884.55m), (outputs["out_Paid"], outputs["out_ClosingBalance"]));
    }
}
