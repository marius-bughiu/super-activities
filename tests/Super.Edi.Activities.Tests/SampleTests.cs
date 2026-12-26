using System.Activities;
using System.Activities.XamlIntegration;
using Xunit;

namespace Super.Edi.Activities.Tests;

/// <summary>Runs the workflow in samples/edi-orders as its README describes.</summary>
public sealed class SampleTests
{
    [Fact]
    public void AnswerOrderReadsAcknowledgesAndAnswers()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "Sample");
        var workflow = ActivityXamlServices.Load(Path.Combine(folder, "AnswerOrder.xaml"), new ActivityXamlServicesSettings { CompileExpressions = true });
        var outputs = WorkflowInvoker.Invoke(workflow, new Dictionary<string, object>
        {
            ["in_OrderFile"] = Path.Combine(folder, "order.x12"),
            ["in_OrderMap"] = File.ReadAllText(Path.Combine(folder, "order-map.json")),
            ["in_AnswerMap"] = File.ReadAllText(Path.Combine(folder, "answer-map.json")),
            ["in_ControlNumber"] = 100
        });
        Assert.Equal("The file has 2 orders with 3 lines.", outputs["out_Summary"]);
        Assert.Contains("AK9*A*2*2*2~", (string)outputs["out_Acknowledgment"]);
        var answer = (string)outputs["out_Answer"];
        Assert.Contains("ST*855*0001~BAK*00*AD*PO-1001*20261201~PO1*1*5*EA*12.50**VN*A-1~PO1*2*1*EA*3**VN*B-2~SE*5*0001~", answer);
        Assert.EndsWith("GE*2*101~IEA*1*000000101~", answer);
        Make.Read(answer);
    }
}
