using Super.Cli.Sarif;
using Xunit;

namespace Super.Cli.Tests;

public sealed class AnalyzerReportTests
{
    private const string Clean = """
        {"Result":"Success","Code":"Analyze","Data":{"Success":true,
          "Summary":{"Critical":0,"Error":0,"Warning":0,"Information":0,"Verbose":0},"Findings":[]}}
        """;

    private const string Violation = """
        {"Result":"Failure","Code":"AnalyzeRuleViolation","ErrorCode":"execution_failed",
         "Message":"private-details","Retry":"RetryWillNotFix","Instructions":"Review the results",
         "Data":{"Success":false,
           "Summary":{"Critical":0,"Error":1,"Warning":0,"Information":0,"Verbose":0},
           "Findings":[{"Level":"Error","ErrorCode":"SUPER-001","RuleName":"Super Initialize must run first",
             "Description":"Place Super Initialize first.","FilePath":"Tests/Late.xaml",
             "ActivityIdRef":"","ActivityDisplayName":"","WorkflowDisplayName":"",
             "AnalyzerItemType":"","AnalyzerItemName":"","Recommendation":"","DocumentationLink":""}]}}
        """;

    [Fact]
    public void SuccessfulAnalysisCanContainErrorsAndKeepsActivityAndProjectLocations()
    {
        var report = AnalyzerReport.Parse("""
            {"Result":"Success","Code":"Analyze","Data":{"Success":true,
              "Summary":{"Critical":1,"Error":1,"Warning":2,"Information":1,"Verbose":1},
              "Findings":[
                {"Level":"Warning","ErrorCode":"ST-MRD-011","RuleName":"Write Line Usage",
                 "ActivityIdRef":"WriteLine_2","ActivityDisplayName":"Check order","FilePath":"C:\\Orders\\Main.xaml",
                 "Description":"WriteLine activity usage at Check order.","Recommendation":"Use Log Message.",
                 "DocumentationLink":"https://docs.uipath.com/studio/standalone/latest/user-guide/st-mrd-011"},
                {"Level":"Warning","ErrorCode":"ST-MRD-011","RuleName":"Write Line Usage",
                 "ActivityIdRef":"WriteLine_1","ActivityDisplayName":"Check order","FilePath":"C:\\Orders\\Main.xaml",
                 "Description":"WriteLine activity usage at Check order."},
                {"Level":"Error","ErrorCode":"ST-NMG-004","Description":"Repeated name.",
                 "ActivityIdRef":"WriteLine_1","ActivityDisplayName":"","FilePath":"Main.xaml"},
                {"Level":"Critical","ErrorCode":"ST-USG-010","Description":"Unused dependency.",
                 "AnalyzerItemType":"Dependency","AnalyzerItemName":"Example.Activities","FilePath":"C:\\Orders"},
                {"Level":"Information","ErrorCode":"ST-ANA-003","FilePath":"project.json",
                 "Description":"Expand to see details","Recommendation":"Workflow count:\n* 1 workflow\n"},
                {"Level":"Verbose","ErrorCode":"TEST-001","Description":"Detail","FilePath":"Main.xaml"}
              ]}}
            """);

        Assert.Equal("uip rpa analyze", report.Source);
        Assert.Equal(["warning", "warning", "error", "error", "note", "none"], report.Findings.Select(f => f.Level));
        var first = report.Findings[0];
        Assert.Equal("ST-MRD-011", first.RuleId);
        Assert.Equal("Write Line Usage", first.RuleName);
        Assert.Equal("WriteLine activity usage at Check order.", first.Description);
        Assert.Equal("Use Log Message.", first.Recommendation);
        Assert.Equal("https://docs.uipath.com/studio/standalone/latest/user-guide/st-mrd-011", first.DocumentationLink);
        Assert.Equal(@"C:\Orders\Main.xaml", first.FilePath);
        Assert.Equal("Check order", first.DisplayName);
        Assert.Equal("WriteLine_2", first.IdRef);
        Assert.Equal(first.DisplayName, report.Findings[1].DisplayName);
        Assert.Equal("WriteLine_1", report.Findings[1].IdRef);
        Assert.Null(report.Findings[2].DisplayName);
        Assert.Equal("WriteLine_1", report.Findings[2].IdRef);
        Assert.Equal("Dependency", report.Findings[3].ItemType);
        Assert.Equal("Example.Activities", report.Findings[3].ItemName);
        Assert.Equal("Workflow count:\n* 1 workflow\n", report.Findings[4].Recommendation);
    }

    [Fact]
    public void RuleViolationExitStillCarriesUsableFindings()
    {
        var item = Assert.Single(AnalyzerReport.Parse(Violation).Findings);
        Assert.Equal(new AnalyzerFinding("SUPER-001", "Super Initialize must run first", "error",
            "Place Super Initialize first.", "", null, "Tests/Late.xaml", null, null, null, null), item);
        var critical = Violation.Replace("\"Critical\":0,\"Error\":1", "\"Critical\":1,\"Error\":0")
            .Replace("\"Level\":\"Error\"", "\"Level\":\"Critical\"");
        Assert.Equal("error", Assert.Single(AnalyzerReport.Parse(critical).Findings).Level);
    }

    [Fact]
    public void EmptyResultsMustHaveTheRequestedShape()
    {
        Assert.Empty(AnalyzerReport.Parse(Clean).Findings);
        Assert.Empty(AnalyzerReport.Parse("{}", studio: true).Findings);
        Reject("{}");
        Reject(Clean, studio: true);
    }

    [Theory]
    [InlineData("AnalyzeRuleViolation", "RestoreFailed")]
    [InlineData("execution_failed", "authentication_failed")]
    [InlineData("\"Success\":false", "\"Success\":true")]
    [InlineData("\"Error\":1", "\"Error\":0")]
    [InlineData("\"Warning\":0", "\"Warning\":1")]
    [InlineData("\"Critical\":0,", "")]
    [InlineData("\"Verbose\":0", "\"Verbose\":\"0\"")]
    [InlineData("\"Information\":0", "\"Other\":0")]
    [InlineData("\"Level\":\"Error\"", "\"Level\":\"Unrecognized\"")]
    [InlineData("\"SUPER-001\"", "null")]
    [InlineData("\"Tests/Late.xaml\"", "{}")]
    [InlineData("\"Description\"", "\"NoDescription\"")]
    [InlineData("\"ActivityIdRef\":\"\"", "\"ActivityIdRef\":123")]
    [InlineData("\"Findings\"", "\"Messages\"")]
    [InlineData("\"Data\":", "\"Data\":{},\"Data\":")]
    public void RejectsIncompleteOrMismatchedCliReports(string original, string replacement)
    {
        Assert.Contains(original, Violation);
        Reject(Violation.Replace(original, replacement));
    }

    [Fact]
    public void FailedAnalysisWithNoErrorOrCriticalFindingsIsNotACompletedRun()
    {
        Reject(Violation.Replace("\"Error\":1,\"Warning\":0", "\"Error\":0,\"Warning\":1")
            .Replace("\"Level\":\"Error\"", "\"Level\":\"Warning\""));
        Reject(Clean.Replace("\"Success\":true", "\"Success\":false"));
        Reject(Clean.Replace("\"Analyze\"", "\"Build\""));
    }

    [Fact]
    public void StudioUsesAnExplicitDictionaryAndPreservesRepeatedMessagesWithoutRunKeys()
    {
        const string studio = """
            {
              "cae2abff-5e1e-49db-b23f-83005278ad45": {
                "ErrorCode":"ST-NMG-001","ErrorSeverity":"Warning","FilePath":"Main.xaml",
                "Description":"Check the name.","ActivityDisplayName":null,
                "Item":{"Name":"amount","Type":"Variable"},"Recommendation":"Rename it.",
                "URL":"https://docs.uipath.com/studio/standalone/latest/user-guide/st-nmg-001"},
              "6c7f7f13-e42b-4bb3-b892-ca547c4c8dd4": {
                "ErrorCode":"ST-NMG-001","ErrorSeverity":"Info","Description":"Check the name.",
                "FilePath":"Main.xaml","ActivityDisplayName":"Check order","Item":null},
              "b7b88fe0-c255-4942-b6d5-2159c8b7b8c5": {
                "ErrorCode":null,"ErrorSeverity":"Error","Description":"Empty workflow.","FilePath":"Empty.xaml"}
            }
            """;
        Reject(studio);
        var report = AnalyzerReport.Parse(studio, studio: true);
        Assert.Equal("Studio.CommandLine.exe", report.Source);
        Assert.Equal(["warning", "note", "error"], report.Findings.Select(f => f.Level));
        Assert.Equal(new AnalyzerFinding("ST-NMG-001", "ST-NMG-001", "warning", "Check the name.", "Rename it.",
            "https://docs.uipath.com/studio/standalone/latest/user-guide/st-nmg-001", "Main.xaml",
            null, null, "Variable", "amount"), report.Findings[0]);
        Assert.Equal("Check order", report.Findings[1].DisplayName);
        Assert.Equal("UIPATH-ANALYZER", report.Findings[2].RuleId);
    }

    [Theory]
    [InlineData("""{"private-details":""")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"private-details":null}""")]
    [InlineData("""{"private-details":{"RuleId":"ST-NMG-001","Severity":"Info","ErrorsDescription":[]}}""")]
    [InlineData("""{"private-details":{"ErrorSeverity":2,"Description":"Wrong type","FilePath":"Main.xaml"}}""")]
    public void RejectsMalformedDocumentsAndOtherExportsWithoutEchoingTheInput(string json)
    {
        Reject(json);
        Reject(json, studio: true);
    }

    private static void Reject(string json, bool studio = false)
    {
        var error = Assert.Throws<InvalidDataException>(() => AnalyzerReport.Parse(json, studio));
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("private-details", error.Message);
    }
}
