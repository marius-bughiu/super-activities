using System.Xml.Linq;
using Xunit;

namespace Super.Activities.Tests;

/// <summary>Runs the HTML report and the Robot check and compares their output with the documented lines.</summary>
public sealed class TemplateWorkflowTests
{
    [Fact]
    public Task TheReportHasOneRowForEachOrder() => MatchesItsGuide("Samples/html-report");

    [Fact]
    public Task TheRobotCheckReportsEachMistake() => MatchesItsGuide("Template");

    private static async Task MatchesItsGuide(string folder)
    {
        using var output = new StringWriter();
        var job = new Job(WorkflowFile.Compile(XDocument.Parse(WorkflowFile.Read($"{folder}/Main.xaml"))),
            extensions: [output, RobotJob.In(Path.Combine(AppContext.BaseDirectory, folder))]);
        job.App.Run();
        Assert.Null((await job.Completed).TerminationException);
        var guide = WorkflowFile.Read($"{folder}/README.md").ReplaceLineEndings("\n").Split("```")[1].Split('\n')[1..^1];
        // The text is part of a list in one of the guides.
        var indent = guide[0].Length - guide[0].TrimStart().Length;
        Assert.Equal(guide.Select(line => line[indent..]), output.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
    }
}
