using System.Activities;
using Xunit;

namespace Super.Data.Activities.Tests;

/// <summary>Runs the workflow in samples/data-files as its README describes.</summary>
public sealed class SampleTests : Folder
{
    [Fact]
    public void LoadOrdersAddsTheOpenAmounts()
    {
        string sample = Path.Combine(AppContext.BaseDirectory, "Sample");
        var outputs = WorkflowInvoker.Invoke(WorkflowFile.Compile(File.ReadAllText(Path.Combine(sample, "LoadOrders.xaml"))), new Dictionary<string, object>
        {
            ["in_CsvFile"] = Path.Combine(sample, "orders.csv"),
            ["in_SettingsFile"] = Path.Combine(sample, "settings.yaml"),
            ["in_ParquetFile"] = At("orders.parquet")
        });
        Assert.Equal((3250.50m, 4L), (outputs["out_Total"], outputs["out_Rows"]));
        using var file = new ParquetSource(At("orders.parquet"));
        Assert.Equal(["string", "string", "decimal(18,2)", "timestamp(us)", "string"], file.Fields.Select(field => field.Type.ToString()));
        Assert.Equal("0001", file.ReadAll(10, default).Rows[0]["OrderId"]);
    }
}
