using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using Xunit;
using static Super.Json.Activities.Tests.Workflow;

namespace Super.Json.Activities.Tests;

public sealed class ReferenceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("super-json-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // Runs the example of each reference page with one output bound.
    [Theory]
    [InlineData("QueryJson", "Value", "x:String", "A17")]
    [InlineData("SetJsonValue", "Result", "linq:JToken", """{"customer":{"city":"Cluj"}}""")]
    [InlineData("RemoveJsonValue", "Result", "linq:JToken", """{"id":1}""")]
    [InlineData("MergeJson", "Result", "linq:JToken", """{"a":1,"b":2}""")]
    [InlineData("PatchJson", "Result", "linq:JToken", """{"a":2}""")]
    [InlineData("CompareJson", "AreEqual", "x:Boolean", "True")]
    [InlineData("ReadJsonLines", "RecordCount", "x:Int64", "3")]
    [InlineData("WriteJsonLines", "RecordCount", "x:Int64", "1")]
    [InlineData("ValidateJsonSchema", "IsValid", "x:Boolean", "True")]
    public void TheExampleOfThePageReturnsItsResult(string name, string output, string type, string expected)
    {
        var page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Reference", name + ".md"));
        var example = XElement.Parse(Regex.Match(page, "```xml\\s*(.*?)```", RegexOptions.Singleline).Groups[1].Value);
        example.SetAttributeValue(output, "[out_Result]");
        var file = Path.Combine(_folder, "records.jsonl");
        if (example.Attribute("FilePath") is { } path) path.Value = file;
        if (name == "ReadJsonLines") File.WriteAllText(file, "1\n2\n3\n");
        var xaml = $"""
            <Activity x:Class="Example" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:linq="clr-namespace:Newtonsoft.Json.Linq;assembly=Newtonsoft.Json">
              <x:Members><x:Property Name="out_Result" Type="OutArgument({type})" /></x:Members>
              <TextExpression.ReferencesForImplementation>
                <sco:Collection x:TypeArguments="AssemblyReference" xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=System.Private.CoreLib">
                  <AssemblyReference>Newtonsoft.Json</AssemblyReference>
                  <AssemblyReference>Super.Json.Activities</AssemblyReference>
                </sco:Collection>
              </TextExpression.ReferencesForImplementation>
              {example}
            </Activity>
            """;
        var result = Run(WorkflowFile.Compile(xaml, text => new MemoryStream(Encoding.UTF8.GetBytes(text))))["out_Result"];
        Assert.Equal(expected, result is JToken token ? Text(token) : result.ToString());
        if (name == "WriteJsonLines") Assert.Equal("{\"id\":1}\n", File.ReadAllText(file));
    }
}
