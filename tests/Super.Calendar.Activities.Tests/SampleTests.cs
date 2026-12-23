using System.Activities;
using System.Globalization;
using System.Xml.Linq;
using Super.Activities.Tests;
using Xunit;

namespace Super.Calendar.Activities.Tests;

public sealed class SampleTests
{
    private static readonly Lazy<Activity> Workflow = new(() =>
        WorkflowFile.Compile(XDocument.Parse(WorkflowFile.Read("Samples/SlaDeadline.xaml"))));

    // The rows of the README, once with each holiday file.
    [Theory]
    [InlineData("holidays.csv")]
    [InlineData("holidays.ics")]
    public void TheSampleGivesTheDocumentedDeadlinesWithBothFiles(string file)
    {
        Assert.Equal([(true, "2026-03-30 15:00 +02:00"), (false, "2026-12-24 17:00 +01:00"), (true, "2026-12-28 15:00 +01:00")],
        [
            Run(new(2026, 3, 27, 15, 0, 0), file), Run(new(2026, 12, 23, 18, 30, 0), file), Run(new(2026, 12, 24, 15, 0, 0), file)
        ]);
    }

    [Fact]
    public void BothHolidayFilesListTheSameDays()
    {
        var csv = HolidayReader.ReadFile(Sample("holidays.csv"));
        Assert.Equal(18, csv.Length);
        Assert.Equal(csv, HolidayReader.ReadFile(Sample("holidays.ics")).Order());
    }

    private static (bool Open, string Deadline) Run(DateTime receivedAt, string file)
    {
        var outputs = WorkflowInvoker.Invoke(Workflow.Value, new Dictionary<string, object>
        {
            ["in_ReceivedAt"] = receivedAt, ["in_HolidayFile"] = Sample(file)
        }, TimeSpan.FromSeconds(30));
        return ((bool)outputs["out_IsOpen"],
            ((DateTimeOffset)outputs["out_Deadline"]).ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture));
    }

    private static string Sample(string file) => Path.Combine(AppContext.BaseDirectory, "Samples", file);
}
