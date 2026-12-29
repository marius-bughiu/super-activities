using System.Data;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Super.Data.Activities.Tests;

public sealed class ReferenceTests : Folder
{
    // Runs the example of each reference page with one output bound, in Visual Basic and in C#.
    [Theory]
    [InlineData("ReadParquet", "Table", "sd:DataTable", "1")]
    [InlineData("WriteParquet", "RowCount", "x:Int64", "1")]
    [InlineData("GetParquetSchema", "RowCount", "x:Int64", "1")]
    [InlineData("ReadAvro", "Table", "sd:DataTable", "1")]
    [InlineData("WriteAvro", "RowCount", "x:Int64", "1")]
    [InlineData("ForEachDataBatch", "RowCount", "x:Int64", "1")]
    [InlineData("ConvertCsvToParquet", "RowCount", "x:Int64", "4")]
    [InlineData("ConvertParquetToCsv", "RowCount", "x:Int64", "1")]
    [InlineData("ReadYaml", "Result", "linq:JToken", """{"queue":"Invoices"}""")]
    [InlineData("WriteYaml", "Text", "x:String", "- 1\n- 2\n")]
    [InlineData("ConvertYamlToJson", "Json", "x:String", """{"retries":3}""")]
    public void TheExampleOfThePageReturnsItsResult(string name, string output, string type, string expected)
    {
        var table = Make.Column<int>("Id", 1);
        TableWriter.ToParquet(At("orders.parquet"), table, null, default, 10, default);
        TableWriter.ToAvro(At("orders.avro"), table, null, null, default, default);
        if (name == "ConvertCsvToParquet")
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Sample", "orders.csv"), At("orders.csv"));
        var page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Reference", name + ".md"));
        foreach (bool csharp in new[] { false, true })
        {
            var example = XElement.Parse(Regex.Match(page, "```xml\\s*(.*?)```", RegexOptions.Singleline).Groups[1].Value);
            foreach (var path in example.Attributes().Where(attribute => attribute.Name.LocalName is "FilePath" or "SourceFile" or "TargetFile")) path.Value = At(path.Value);
            if (example.Attribute("Table") is { } input) input.Value = "[in_Table]";
            example.SetAttributeValue(output, "[out_Result]");
            if (csharp) ToCSharp(example, type, output);
            var xaml = $"""
                <Activity x:Class="Example" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:sd="clr-namespace:System.Data;assembly=System.Data.Common"
                    xmlns:mca="clr-namespace:Microsoft.CSharp.Activities;assembly=System.Activities"
                    xmlns:linq="clr-namespace:Newtonsoft.Json.Linq;assembly=Newtonsoft.Json">
                  <x:Members><x:Property Name="in_Table" Type="InArgument(sd:DataTable)" /><x:Property Name="out_Result" Type="OutArgument({type})" /></x:Members>
                  <TextExpression.ReferencesForImplementation>
                    <sco:Collection x:TypeArguments="AssemblyReference" xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=System.Private.CoreLib">
                      <AssemblyReference>System.Private.CoreLib</AssemblyReference>
                      <AssemblyReference>System.Runtime</AssemblyReference>
                      <AssemblyReference>System.Data.Common</AssemblyReference>
                      <AssemblyReference>Newtonsoft.Json</AssemblyReference>
                      <AssemblyReference>Super.Data.Activities</AssemblyReference>
                    </sco:Collection>
                  </TextExpression.ReferencesForImplementation>
                  {example}
                </Activity>
                """;
            var result = System.Activities.WorkflowInvoker.Invoke(WorkflowFile.Compile(xaml), new Dictionary<string, object> { ["in_Table"] = table })["out_Result"];
            Assert.Equal(expected, result switch
            {
                JToken token => token.ToString(Newtonsoft.Json.Formatting.None),
                DataTable rows => rows.Rows.Count.ToString(),
                _ => result.ToString()
            });
            if (name == "ConvertCsvToParquet")
            {
                using var file = new ParquetSource(At("orders.parquet"));
                var orders = file.ReadAll(4, default);
                Assert.Equal(5, orders.Columns.Count);
                Assert.All(orders.Columns.Cast<DataColumn>(), column => Assert.Equal(typeof(string), column.DataType));
                Assert.Equal("0002", orders.Rows[1]["OrderId"]);
                Assert.Equal("Fabrikam, Inc.", orders.Rows[1]["Customer"]);
                Assert.True(orders.Rows[2].IsNull("Amount"));
            }
        }
    }

    // A C# project stores its expressions as CSharpValue and CSharpReference elements.
    private static void ToCSharp(XElement example, string type, string output)
    {
        XNamespace activities = "http://schemas.microsoft.com/netfx/2009/xaml/activities", x = "http://schemas.microsoft.com/winfx/2006/xaml",
            csharp = "clr-namespace:Microsoft.CSharp.Activities;assembly=System.Activities";
        void Replace(string property, string argument, string value, string type)
        {
            if (example.Attribute(property) is not { } attribute) return;
            string text = property == output ? "out_Result" : attribute.Value[1..^1].Replace("New ", "new ");
            attribute.Remove();
            example.AddFirst(new XElement(example.Name + "." + property, new XElement(activities + argument, new XAttribute(x + "TypeArguments", type),
                new XElement(csharp + value, new XAttribute(x + "TypeArguments", type), text))));
        }
        Replace(output, "OutArgument", "CSharpReference", type);
        Replace("Table", "InArgument", "CSharpValue", "sd:DataTable");
        Replace("Value", "InArgument", "CSharpValue", "x:Object");
    }
}
