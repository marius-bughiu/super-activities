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
        Environment.SetEnvironmentVariable("SUPER_DISABLED", null);
        Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", null);
        foreach (var field in typeof(Super.Extensions.SuperExtensionsSettingKeys).GetFields())
            if (field.IsLiteral && field.GetRawConstantValue() is string key)
                Environment.SetEnvironmentVariable(Super.Extensions.RunConfiguration.Variable(key), null);
    }
}
