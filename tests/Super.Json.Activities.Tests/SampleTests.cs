using System.Activities;
using Newtonsoft.Json.Linq;
using Xunit;
using static Super.Json.Activities.Tests.Workflow;

namespace Super.Json.Activities.Tests;

public sealed class SampleTests : IDisposable
{
    private static readonly Lazy<Activity> Order = new(() => WorkflowFile.Compile("UpdateOrder.xaml"));
    private readonly string _folder = Directory.CreateTempSubdirectory("super-json-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private const string Before = """
        {
          "id": "A17", "status": "Open", "updatedAt": "2026-12-01T08:00:00Z", "internalNote": "Call first",
          "customer": { "name": "Ada", "phone": "555-0100" },
          "lines": [ { "sku": "PEN", "quantity": 12, "amount": 18 }, { "sku": "INK", "quantity": 1, "amount": 7 } ]
        }
        """;
    private const string Changes = """{ "updatedAt": "2026-12-02T09:30:00Z", "customer": { "phone": null, "city": "Cluj" } }""";

    [Fact]
    public void TheOrderSampleReturnsTheDocumentedResult()
    {
        var result = Run(Order.Value, ("in_Order", Before), ("in_Changes", Changes));
        var order = (JToken)result["out_Order"];
        Assert.Equal(29.9, (double)order["totals"]!["net"]!, precision: 9);
        Assert.Equal("2026-12-02T09:30:00Z", (string?)order["updatedAt"]);
        Assert.Equal(["PEN"], Assert.IsType<string[]>(result["out_LargeLines"]));
        Assert.Equal(["Removed /internalNote", "Removed /customer/phone", "Added /customer/city", "Added /lines/2", "Added /totals"],
            Assert.IsType<JsonDifference[]>(result["out_Differences"]).Select(item => item.ToString()));
    }

    [Fact]
    public void TheOrderSampleStopsAtAClosedOrder() =>
        Assert.Contains("Patch operation 1 (test) failed", Assert.Throws<InvalidOperationException>(() =>
            Run(Order.Value, ("in_Order", Before.Replace("Open", "Closed")), ("in_Changes", Changes))).Message);

    [Fact]
    public void TheExportSampleKeepsTheOpenOrdersOfEveryBatch()
    {
        var (input, output) = (Path.Combine(_folder, "in.jsonl"), Path.Combine(_folder, "out.jsonl"));
        var workflow = WorkflowFile.Compile("FilterExport.xaml");
        File.WriteAllText(input, "{\"id\":\"A17\",\"status\":\"Open\",\"total\":29.9}\n{\"id\":\"A18\",\"status\":\"Closed\",\"total\":12}\n{\"id\":\"A19\",\"status\":\"Open\",\"total\":4.5}\n");
        File.WriteAllText(output, "output of an earlier run");
        var result = Run(workflow, ("in_InputFile", input), ("in_OutputFile", output));
        Assert.Equal((3L, 2L), ((long)result["out_Read"], (long)result["out_Written"]));
        Assert.Equal("{\"id\":\"A17\",\"status\":\"Open\",\"total\":29.9}\n{\"id\":\"A19\",\"status\":\"Open\",\"total\":4.5}\n", File.ReadAllText(output));

        File.WriteAllLines(input, Enumerable.Range(0, 5000).Select(i => $$"""{"id":{{i}},"status":"{{(i % 5 == 0 ? "Open" : "Closed")}}"}"""));
        result = Run(workflow, ("in_InputFile", input), ("in_OutputFile", output));
        Assert.Equal((5000L, 1000L), ((long)result["out_Read"], (long)result["out_Written"]));
        Assert.Equal(1000, File.ReadLines(output).Count());
        Assert.StartsWith("""{"id":4995,""", File.ReadLines(output).Last());
    }
}
