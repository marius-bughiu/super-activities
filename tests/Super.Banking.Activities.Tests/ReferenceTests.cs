using System.Data;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Super.Banking.Activities.Tests;

public sealed class ReferenceTests : Folder
{
    // Runs the example of each reference page with one output bound, in Visual Basic and in C#.
    [Theory]
    [InlineData("ReadBankStatement", "Format", "x:String", "MT940")]
    [InlineData("CreatePaymentFile", "Count", "x:Int32", "2")]
    [InlineData("ReadPaymentStatusReport", "GroupStatus", "x:String", "ACCP")]
    public void TheExampleOfThePageReturnsItsResult(string name, string output, string type, string expected)
    {
        var table = PaymentFileTests.Table();
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Sample", "statement.sta"), At("statement.xml"));
        File.WriteAllText(At("status.xml"), StatusReportTests.Report("<GrpSts>ACCP</GrpSts>", ""));
        var page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Reference", name + ".md"));
        foreach (bool csharp in new[] { false, true })
        {
            var example = XElement.Parse(Regex.Match(page, "```xml\\s*(.*?)```", RegexOptions.Singleline).Groups[1].Value);
            foreach (var path in example.Attributes().Where(attribute => attribute.Name.LocalName == "FilePath")) path.Value = At(path.Value);
            if (example.Attribute("Payments") is { } input) input.Value = "[in_Table]";
            example.SetAttributeValue(output, "[out_Result]");
            if (name == "CreatePaymentFile") File.Delete(At("payments.xml"));
            if (csharp) ToCSharp(example, type, output);
            var xaml = $"""
                <Activity x:Class="Example" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:sd="clr-namespace:System.Data;assembly=System.Data.Common"
                    xmlns:s="clr-namespace:System;assembly=System.Private.CoreLib"
                    xmlns:mca="clr-namespace:Microsoft.CSharp.Activities;assembly=System.Activities">
                  <x:Members><x:Property Name="in_Table" Type="InArgument(sd:DataTable)" /><x:Property Name="out_Result" Type="OutArgument({type})" /></x:Members>
                  <TextExpression.ReferencesForImplementation>
                    <sco:Collection x:TypeArguments="AssemblyReference" xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=System.Private.CoreLib">
                      <AssemblyReference>System.Private.CoreLib</AssemblyReference>
                      <AssemblyReference>System.Runtime</AssemblyReference>
                      <AssemblyReference>System.Data.Common</AssemblyReference>
                      <AssemblyReference>Super.Banking.Activities</AssemblyReference>
                    </sco:Collection>
                  </TextExpression.ReferencesForImplementation>
                  {example}
                </Activity>
                """;
            var result = System.Activities.WorkflowInvoker.Invoke(WorkflowFile.Compile(xaml), new Dictionary<string, object> { ["in_Table"] = table })["out_Result"];
            Assert.Equal(expected, result.ToString());
        }
    }

    // Studio writes a Decimal or an Integer variable into the optional numbers.
    [Theory]
    [InlineData("100.51D", true)]
    [InlineData("100.52D", false)]
    public void TheExpectedNumbersTakeOrdinaryExpressions(string total, bool matches)
    {
        var workflow = WorkflowFile.Compile($"""
            <Activity x:Class="Example" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:sd="clr-namespace:System.Data;assembly=System.Data.Common"
                xmlns:banking="clr-namespace:Super.Banking.Activities;assembly=Super.Banking.Activities">
              <x:Members><x:Property Name="in_Table" Type="InArgument(sd:DataTable)" /></x:Members>
              <banking:CreatePaymentFile FilePath="{At("pay.xml")}" Payments="[in_Table]" MessageId="RUN-1" DebtorName="Example Company" DebtorIban="{Iban}"
                  ExecutionDate="[Date.Today]" ExpectedCount="[1 + 1]" ExpectedTotal="[{total}]" />
            </Activity>
            """);
        void Run() => System.Activities.WorkflowInvoker.Invoke(workflow, new Dictionary<string, object> { ["in_Table"] = PaymentFileTests.Table() });
        if (matches) Run();
        else Assert.Contains("is not ExpectedTotal", Assert.Throws<InvalidDataException>(Run).Message);
        Assert.Equal(matches, File.Exists(At("pay.xml")));
    }

    // A C# project stores its expressions as CSharpValue and CSharpReference elements.
    private static void ToCSharp(XElement example, string type, string output)
    {
        XNamespace activities = "http://schemas.microsoft.com/netfx/2009/xaml/activities", x = "http://schemas.microsoft.com/winfx/2006/xaml",
            csharp = "clr-namespace:Microsoft.CSharp.Activities;assembly=System.Activities";
        void Replace(string property, string argument, string value, string type)
        {
            if (example.Attribute(property) is not { } attribute) return;
            string text = property == output ? "out_Result" : attribute.Value[1..^1];
            attribute.Remove();
            example.AddFirst(new XElement(example.Name + "." + property, new XElement(activities + argument, new XAttribute(x + "TypeArguments", type),
                new XElement(csharp + value, new XAttribute(x + "TypeArguments", type), text))));
        }
        Replace(output, "OutArgument", "CSharpReference", type);
        Replace("Payments", "InArgument", "CSharpValue", "sd:DataTable");
        Replace("ExecutionDate", "InArgument", "CSharpValue", "s:DateTime");
    }
}
