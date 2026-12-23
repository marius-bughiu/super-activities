using System.Activities;
using Xunit;

namespace Super.Guardrails.Activities.Tests;

[CollectionDefinition("Guardrail environment", DisableParallelization = true)]
public sealed class GuardrailEnvironment { }

[Collection("Guardrail environment")]
public sealed class DisabledPolicyTests
{
    [Fact]
    public void WithoutAccessToPolicyTheDecisionFailsClosedAndOtherChecksRemainLocal()
    {
        var previous = Environment.GetEnvironmentVariable("SUPER_DISABLED");
        try
        {
            Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
            var result = WorkflowInvoker.Invoke(new CheckOutputPolicy { Text = "Order confirmed." });
            Assert.False(Assert.IsType<bool>(result["Allowed"]));
            Assert.Equal(["output.invalid-policy"], Assert.IsType<string[]>(result["Violations"]));
            var screen = WorkflowInvoker.Invoke(new ScreenPromptInjection { Text = "Order confirmed." });
            Assert.False(Assert.IsType<bool>(screen["Flagged"]));
        }
        finally { Environment.SetEnvironmentVariable("SUPER_DISABLED", previous); }
    }
}
