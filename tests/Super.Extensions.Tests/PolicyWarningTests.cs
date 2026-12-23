using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using UiPath.Robot.Activities.Api;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions.Tests;

public sealed class PolicyWarningTests
{
    private const string Asset = "private-policy-asset";

    [Fact]
    public void MissingActivityRulesAssetSharesTheWarningLimitAcrossRetries()
    {
        VerifyRetries(new()
        {
            [SuperExtensionsSettingKeys.ActivityRules] = $"asset:{Asset}",
        }, "Activity rules", "[]");
    }

    [Fact]
    public void InvalidVolumePolicySharesTheWarningLimitAcrossRetries()
    {
        // Invalid volume settings alone still allow attachment. A missing threshold
        // asset fails the binding after each volume read and forces a fresh resolver.
        VerifyRetries(new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"private-option":true}""",
            [SuperExtensionsSettingKeys.FailureThreshold] = $"asset:{Asset}",
        }, "Volume policy", "5");
    }

    private static void VerifyRetries(Dictionary<string, object> project, string policy, string replacement)
    {
        var root = new Sequence();
        for (int i = 0; i < 7; i++) root.Activities.Add(new SuperInitialize());
        root.Activities.Add(new SuperInitialize
        {
            Configuration = new InArgument<Dictionary<string, string>>(_ => new Dictionary<string, string>
            {
                { Asset, replacement },
                { SuperExtensionsSettingKeys.VolumePolicy, "{}" },
            })
        });

        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var host = (RecordingExecutorRuntime)runtime;
        host.Settings = new DictionarySettingsReader(project);
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(runtime);
        // Reusing the definition and Robot must still give the next run its own budget.
        for (int run = 0; run < 2; run++)
        {
            host.Entries.Clear();
            invoker.Invoke(TimeSpan.FromSeconds(30));
            var warnings = host.Entries.Where(entry => entry.Message.EndsWith("[SUPER-D013]")).ToArray();
            Assert.Equal(3, warnings.Length);
            Assert.All(warnings, entry =>
            {
                Assert.Equal(TraceEventType.Warning, entry.Level);
                Assert.Contains(policy, entry.Message);
            });
            Assert.Single(host.Entries, entry => entry.Message.Contains("binding=initial status=Failed"));
            Assert.Single(host.Entries, entry => entry.Message.Contains("Super recovered after retry"));
            Assert.DoesNotContain(host.Entries, entry => entry.Message.Contains("private-"));
        }
    }
}
