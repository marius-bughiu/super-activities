using System.Runtime.CompilerServices;
using Super.AppInsights.Activities;
using Super.Extensions;
using Xunit;

// Tests that simulate a Robot replace the ambient host and project settings.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

internal static class TestEnvironment
{
    [ModuleInitializer]
    internal static void IsolateAppInsights()
    {
        // A developer's real job endpoint or identity must never override a loopback fixture.
        // The test host is a separate process. Individual tests install synthetic overrides.
        MachineConfiguration.Source = MachineConfiguration.EmptySource;
        Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING", null);
        Environment.SetEnvironmentVariable(AppInsightsIdentity.SecretVariable, null);
        Environment.SetEnvironmentVariable("OTEL_SDK_DISABLED", null);
        Environment.SetEnvironmentVariable("SUPER_DISABLED", null);
        Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS", null);
        Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", null);
        foreach (var type in new[] { typeof(AppInsightsSettingKeys), typeof(SuperExtensionsSettingKeys) })
        {
            foreach (var field in type.GetFields())
                if (field.IsLiteral && field.GetRawConstantValue() is string key)
                    Environment.SetEnvironmentVariable(RunConfiguration.Variable(key), null);
        }
        Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_STATSBEAT_DISABLED", "true");
        Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_SDKSTATS_DISABLED_ALL", "true");
        // Without this the SDK asks the virtual machine metadata service after its first successful send.
        Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_SDKSTATS_DISABLED", "true");
    }
}
