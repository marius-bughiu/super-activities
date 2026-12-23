using System.Activities;
using System.Activities.XamlIntegration;
using Super.Extensions;
using Xunit;

namespace Super.Config.Activities.Tests;

public sealed class MigrationTests
{
    [Fact]
    public void SameEntryWorkflowReadsTwoDeploymentsAndFailsBeforeWorkOnInvalidInput()
    {
        _ = typeof(SuperInitialize).Assembly;
        var folder = Path.Combine(AppContext.BaseDirectory, "Sample");
        var entry = ActivityXamlServices.Load(Path.Combine(folder, "InitializeSettings.xaml"),
            new ActivityXamlServicesSettings { CompileExpressions = true });
        var invoker = new WorkflowInvoker(entry);

        var inputs = new Dictionary<string, object> { ["in_SettingsFile"] = Path.Combine(folder, "config.json") };
        var first = invoker.Invoke(inputs);
        Assert.Equal(1, first["out_MaxRetries"]);
        Assert.Equal("Orders-Development", first["out_Queue"]);
        var original = Assert.IsType<Dictionary<string, string>>(first["out_Sources"]);
        Assert.All(original.Values, v => Assert.Equal("BaseFile", v));

        inputs.Add("in_Environment", "Test");
        var assets = new Dictionary<string, string> { ["Orders_OrchestratorQueueName"] = "Orders-Test" };
        inputs.Add("in_Assets", assets);
        var second = invoker.Invoke(inputs);
        Assert.Equal(2, second["out_MaxRetries"]);
        Assert.Equal("Orders-Test", second["out_Queue"]);
        var sources = Assert.IsType<Dictionary<string, string>>(second["out_Sources"]);
        Assert.Equal("Asset", sources["OrchestratorQueueName"]);
        Assert.Equal("Overlay", sources["MaxRetryNumber"]);

        assets.Add("Orders_MaxRetryNumber", "6");
        var failure = Assert.ThrowsAny<InvalidOperationException>(() => invoker.Invoke(inputs));
        Assert.Contains("MaxRetryNumber", failure.Message);
        Assert.DoesNotContain("Orders-Test", failure.ToString());
    }
}
