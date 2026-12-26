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
        Assert.Equal(["Wait for the portal", "Wait for the price list"], Slowest(summary).Where(IsWait));
        var group = Assert.Single(summary.GetProperty("exceptions"u8).GetProperty("groups"u8).EnumerateArray());
        Assert.Equal(("System.TimeoutException", "Call the price service", 1), (group.GetProperty("exceptionType"u8).GetString(),
            group.GetProperty("displayName"u8).GetString(), group.GetProperty("handled"u8).GetInt32()));
        Assert.Equal(1, summary.GetProperty("activities"u8).GetProperty("faulted"u8).GetInt32());

        // The workflow itself has ended by the time of the final record. It is not one of its own steps.
        using var record = JsonDocument.Parse(Assert.Single(SharedReceiver.For(summary.GetProperty("workflowInstanceId"u8).GetGuid())));
        Assert.False(record.RootElement.GetProperty("partial"u8).GetBoolean());
        string[] slowest = Slowest(record.RootElement);
        Assert.Equal(["Wait for the portal", "Wait for the price list"], slowest.Where(IsWait));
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

    private static string[] Slowest(JsonElement summary)
    {
        var steps = summary.GetProperty("slowest"u8).EnumerateArray().ToArray();
        double[] durations = [.. steps.Select(step => step.GetProperty("durationMs"u8).GetDouble())];
        Assert.Equal(durations.OrderDescending(), durations);
        return [.. steps.Select(step => step.GetProperty("displayName"u8).GetString()!)];
    }

    // A step that loads code for the first time, such as Attach monitoring, can take longer than both waits on a busy machine.
    private static bool IsWait(string name) => name.StartsWith("Wait for ", StringComparison.Ordinal);

    private static string[] Run()
    {
        using var output = new StringWriter();
        SummaryRobot.Create(typeof(SharedReceiver)).Invoke(Main, output);
        return output.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
    }
}
