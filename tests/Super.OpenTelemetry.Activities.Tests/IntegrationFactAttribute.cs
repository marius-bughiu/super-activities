using Xunit;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>
/// A test that needs a service from tools/integration. It is skipped unless the variable that the
/// service exports is set.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class IntegrationFactAttribute : FactAttribute
{
    public IntegrationFactAttribute(string variable)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
            Skip = $"{variable} is not set. See tools/integration/README.md.";
    }
}
