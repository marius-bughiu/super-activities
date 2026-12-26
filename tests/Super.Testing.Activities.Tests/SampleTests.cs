using System.Activities;
using System.Activities.XamlIntegration;
using System.Xml.Linq;
using Super.Diagnostics.Activities;
using Super.Extensions;
using UiPath.Testing.Activities;
using Xunit;

namespace Super.Testing.Activities.Tests;

/// <summary>Runs the test cases in samples/test-cases. A stand-in replaces UiPath's Verify Expression.</summary>
public sealed class SampleTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Sample");

    private static Activity Load(string name)
    {
        var settings = new ActivityXamlServicesSettings { CompileExpressions = true };
        string path = Path.Combine(Folder, name + ".xaml");
        try { return ActivityXamlServices.Load(path, settings); }
        // The Visual Basic compiler occasionally fails on Arm64 while it reads metadata, before any workflow runs.
        catch (NullReferenceException error) when (error.Source == "Microsoft.CodeAnalysis") { return ActivityXamlServices.Load(path, settings); }
    }

    private static List<(bool Result, string Message)> Run(TestJob job, Activity workflow)
    {
        VerifyExpression.Results.Value = [];
        job.Run(workflow);
        return VerifyExpression.Results.Value;
    }

    [Theory]
    [InlineData("CompareOrders")]
    [InlineData("CheckInvoice")]
    [InlineData("RetryOrder")]
    public void EachTestCaseStartsWithSuperInitialize(string name)
    {
        // SUPER-001 is an Error in Studio and also checks test cases.
        var steps = XDocument.Load(Path.Combine(Folder, name + ".xaml")).Root!.Elements().Single(item => item.Name.LocalName == "Sequence").Elements();
        Assert.Equal("SuperInitialize", steps.First(item => !item.Name.LocalName.Contains('.')).Name.LocalName);
    }

    [Fact]
    public void CompareOrders()
    {
        using var job = new TestJob();
        Assert.Equal([(true, "The report has 0 differences.")], Run(job, Load("CompareOrders")));
    }

    [Fact]
    public void CheckInvoice()
    {
        using var job = new TestJob();
        var golden = job.Project.CreateSubdirectory("Snapshots").FullName + "/invoice.json";
        string text = File.ReadAllText(Path.Combine(Folder, "Snapshots", "invoice.json"));
        File.WriteAllText(golden, text);
        var workflow = Load("CheckInvoice");
        Assert.Equal([(true, "")], Run(job, workflow));
        File.WriteAllText(golden, text.Replace("INV-7", "INV-8"));
        Assert.Equal([(false, "- /number: \"INV-8\"\n+ /number: \"INV-7\"")], Run(job, workflow));
    }

    [Fact]
    public void RetryOrder()
    {
        SuperExtensions.Clear();
        var workflow = Load("RetryOrder");
        // The packages of the project start the recorder, as they do on a Robot.
        const string project = """{"dependencies":{"M.Super.Diagnostics.Activities":"[1.0.0]","M.Super.Testing.Activities":"[1.0.0]"}}""";
        Assert.NotNull(typeof(FlightRecorderExtension));
        using (var job = new TestJob(testProfile: true))
        {
            File.WriteAllText(Path.Combine(job.Project.FullName, "project.json"), project);
            Assert.Equal([(true, "'Attempt' ran 3 times. Expected: 3 times."), (true, "'Send order' ran once. Expected: once.")], Run(job, workflow));
            Assert.Equal(2, job.Warnings.Count(warning => warning.Contains("SUPER-D025")));
        }
        // Without the switch there are neither faults nor a recording. The test must not pass then.
        using (var job = new TestJob())
        {
            File.WriteAllText(Path.Combine(job.Project.FullName, "project.json"), project);
            Assert.All(Run(job, workflow), result => Assert.True(!result.Result && result.Message.StartsWith("There is no recording.")));
            Assert.Empty(job.Warnings);
        }
    }
}
