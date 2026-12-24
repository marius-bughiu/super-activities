using System.Activities;
using System.Activities.XamlIntegration;
using System.Text.Json;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class RunSummarySampleTests
{
    // Compile the file once. Both tests run the same definition.
    private static readonly Activity Main = ActivityXamlServices.Load(
        Path.Combine(AppContext.BaseDirectory, "run-summary-sample", "Main.xaml"), new ActivityXamlServicesSettings { CompileExpressions = true });

    [Fact]
    public void TheWorkflowWritesTheSummaryThatItsReadmeDescribes()
    {
        using var json = JsonDocument.Parse(Run()[^1]);
        var summary = json.RootElement;
        Assert.True(summary.GetProperty("partial"u8).GetBoolean());
        Assert.Equal(["Wait for the portal", "Wait for the price list"], summary.GetProperty("slowest"u8).EnumerateArray().Take(2)
            .Select(item => item.GetProperty("displayName"u8).GetString()));
        var group = Assert.Single(summary.GetProperty("exceptions"u8).GetProperty("groups"u8).EnumerateArray());
        Assert.Equal(("System.TimeoutException", "Call the price service", 1), (group.GetProperty("exceptionType"u8).GetString(),
            group.GetProperty("displayName"u8).GetString(), group.GetProperty("handled"u8).GetInt32()));
        Assert.Equal(1, summary.GetProperty("activities"u8).GetProperty("faulted"u8).GetInt32());

        // The workflow itself has ended by the time of the final record. It is not one of its own steps.
        using var record = JsonDocument.Parse(Assert.Single(SharedReceiver.For(summary.GetProperty("workflowInstanceId"u8).GetGuid())));
        Assert.False(record.RootElement.GetProperty("partial"u8).GetBoolean());
        var slowest = record.RootElement.GetProperty("slowest"u8).EnumerateArray().Select(item => item.GetProperty("displayName"u8).GetString()).ToArray();
        Assert.Equal(["Wait for the portal", "Wait for the price list"], slowest.Take(2));
        Assert.DoesNotContain("DynamicActivity", slowest);
    }

    [Fact]
    public void ADisabledRunTakesTheOtherBranch()
    {
        try
        {
            Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
            Assert.Equal("No run summary. Check Super Initialize.", Run()[^1]);
        }
        finally { Environment.SetEnvironmentVariable("SUPER_DISABLED", null); }
    }

    private static string[] Run()
    {
        using var output = new StringWriter();
        SummaryRobot.Create(typeof(SharedReceiver)).Invoke(Main, output);
        return output.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
    }
}
