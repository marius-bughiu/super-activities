using System.Activities;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using System.Text.Json;
using System.Xaml;
using Super.Audit.Activities;
using Super.Extensions;
using Xunit;

namespace Super.Governance.Activities.Tests;

public sealed class AiBudgetSampleTests
{
    // Compile the file once. Both tests run the same definition.
    private static readonly Activity Main = Load();

    private static Activity Load()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "ai-usage", "sample.xaml");
        var settings = new ActivityXamlServicesSettings { CompileExpressions = true };
        // Name the assemblies, because AiCatalogTests loads a second copy of the package.
        var context = new XamlSchemaContext([typeof(Activity).Assembly, typeof(SuperInitialize).Assembly, typeof(GetAiUsageSummary).Assembly,
            typeof(WriteAiAuditRecord).Assembly, typeof(object).Assembly]);
        Activity Read()
        {
            using var reader = new XamlXmlReader(path, context);
            return ActivityXamlServices.Load(reader, settings);
        }
        // The Visual Basic compiler of the runtime fails now and then on Arm64.
        try { return Read(); }
        catch (NullReferenceException) { return Read(); }
    }

    [Theory]
    [InlineData("""{"job": {"calls": 2}}""", 2, 1)]
    [InlineData("", 3, 0)]
    public void TheThirdCaseContinuesWithoutAiWhenTheBudgetIsUsedUp(string budget, int calls, int withoutAi)
    {
        using var job = new AiUsageJob();
        job.Settings[GovernanceSettingKeys.AiBudget] = budget;
        var root = new WorkflowInvoker(Main).UseSuperExtensions(Main, [job.Extension(), job.Received], projectSettings: job.Configuration);
        root.Extensions.Add(TextWriter.Null);
        var result = root.Invoke(AiUsageJob.Limit);

        Assert.Equal(withoutAi, result["out_WithoutAi"]);
        using var usage = JsonDocument.Parse((string)result["out_Usage"]);
        var ai = usage.RootElement.GetProperty("ai");
        Assert.Equal((calls, 400 * calls, 50 * calls), (ai.GetProperty("calls").GetInt32(), ai.GetProperty("inputTokens").GetInt32(), ai.GetProperty("outputTokens").GetInt32()));
        if (budget.Length > 0) Assert.True(Assert.Single(ai.GetProperty("budgets").EnumerateArray()).GetProperty("usedUp").GetBoolean());
        Assert.Equal(withoutAi, job.Budgets.Length);
    }
}
