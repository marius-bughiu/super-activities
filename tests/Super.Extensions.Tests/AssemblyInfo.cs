using Super.Extensions;
using Xunit;

// The framework uses process-global static state (the extension registry and a TypeDescriptor
// provider), so tests must not run in parallel.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

internal static class TestEnvironment
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void IsolateWorkflowSettings()
    {
        // Test hosts must never inherit production switches or capture preferences.
        MachineConfiguration.Source = MachineConfiguration.EmptySource;
        Environment.SetEnvironmentVariable("SUPER_DISABLED", null);
        Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS", null);
        Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", null);
        // A build tool can trace its own steps this way.
        Environment.SetEnvironmentVariable("TRACEPARENT", null);
        Environment.SetEnvironmentVariable("TRACESTATE", null);
        foreach (var name in new[] { "SOURCE", "KEYS", "FAIL_MODE" }) Environment.SetEnvironmentVariable("SUPER_POLICY_" + name, null);
        foreach (var field in typeof(SuperExtensionsSettingKeys).GetFields())
            if (field.IsLiteral && field.GetRawConstantValue() is string key)
                Environment.SetEnvironmentVariable(RunConfiguration.Variable(key), null);
    }
}
