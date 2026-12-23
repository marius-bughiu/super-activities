using System.Xml.Linq;
using UiPath.Core;
using Xunit;

namespace Super.Activities.Tests;

/// <summary>Runs the REFramework sample and the Robot check and compares their output with the documented lines.</summary>
public sealed class ValidationWorkflowTests
{
    // Order 1002 is invalid and ends after one attempt. Order 1003 shows that other errors are repeated.
    [Fact]
    public async Task SampleNeverRepeatsAnInvalidOrder() =>
        Assert.Equal(Documented("Samples/reframework-validation"), await Run("Samples/reframework-validation"));

    // The tests contain UiPath's exception type. Only a project without it adds the note.
    [Fact]
    public async Task RobotCheckReportsEveryProblemInOneException() =>
        Assert.Equal(
            Documented("Validate").Where(line => line != ValidationReport.NoBusinessException)
                .Select(line => line.Replace(typeof(DataValidationException).FullName!, typeof(BusinessRuleException).FullName)),
            await Run("Validate"));

    // The first text block of the guide next to the workflow.
    private static string[] Documented(string folder) =>
        [.. WorkflowFile.Read($"{folder}/README.md").ReplaceLineEndings("\n").Split("```")[1].Split('\n')[1..^1].Select(line => line.Trim())];

    private static async Task<string[]> Run(string folder)
    {
        using var output = new StringWriter();
        var job = new Job(WorkflowFile.Compile(XDocument.Parse(WorkflowFile.Read($"{folder}/Main.xaml"))), extensions: [output]);
        job.App.Run();
        Assert.Null((await job.Completed).TerminationException);
        return output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }
}
