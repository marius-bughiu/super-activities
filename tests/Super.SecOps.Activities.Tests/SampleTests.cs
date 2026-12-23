using System.Activities;
using System.Activities.XamlIntegration;
using System.Data;
using Xunit;

namespace Super.SecOps.Activities.Tests;

/// <summary>Runs the workflow in samples/ioc-report as its README describes.</summary>
public sealed class SampleTests
{
    [Fact]
    public void CheckReportSortsTheIndicators()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "Sample");
        var workflow = ActivityXamlServices.Load(Path.Combine(folder, "CheckReport.xaml"), new ActivityXamlServicesSettings { CompileExpressions = true });
        var list = new DataTable { Columns = { "Value" } };
        list.Rows.Add("203.0.113.0/24");
        list.Rows.Add("*.example.net");
        var outputs = WorkflowInvoker.Invoke(workflow, new Dictionary<string, object>
        {
            ["in_Report"] = File.ReadAllText(Path.Combine(folder, "report.txt")),
            ["in_Blocklist"] = list
        });
        Assert.Equal("The report has 6 indicators. The block list covers 2." + Environment.NewLine
            + "New: billing[@]invoices[.]example[.]com, hxxps://portal[.]example[.]com/login.php, "
            + "9f2c4e1ab07d35868c1e5fa2d3b4966077a81c0d2e4f5b6a7988c9dab0e1f213, T1566.002", outputs["out_Summary"]);
        var content = StixReader.Read((string)outputs["out_Bundle"]);
        Assert.Equal((4, 3, TlpLevel.Amber), (content.Indicators.Length, content.Patterns.Length, content.Tlp));
        Assert.All(content.Patterns, one => Assert.InRange(one.ValidUntil!.Value, DateTime.UtcNow.AddDays(29), DateTime.UtcNow.AddDays(31)));
    }
}
