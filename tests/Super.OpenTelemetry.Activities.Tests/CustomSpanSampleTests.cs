using System.Activities;
using System.Activities.XamlIntegration;
using Super.Extensions;
using Xunit;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.OpenTelemetry.Activities.Tests;

public sealed class CustomSpanSampleTests
{
    private static string Sample(string file) => Path.Combine(AppContext.BaseDirectory, "CustomSpans", file);

    [Fact]
    public void TheSampleSendsTheTraceInItsReadme()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        // The sample uses the default selection.
        job.Settings.Remove(SuperExtensionsSettingKeys.VolumePolicy);
        var workflow = ActivityXamlServices.Load(Sample("Main.xaml"), new ActivityXamlServicesSettings { CompileExpressions = true });
        // A published process compiles the file to a class with this name.
        workflow.DisplayName = "Main";
        job.Run(workflow);
        Assert.Empty(job.Warnings);

        var spans = receiver.Spans;
        var names = spans.ToDictionary(span => span.Id, span => span.ParentId == null ? "Process name" : span.Name);
        Assert.Equal(SampleTests.Tree(Sample("README.md"), 1).Order(), spans.Select(span =>
            (span.ParentId == null ? "" : names[span.ParentId], names[span.Id], span.Status == 2)).Order());

        ReceivedSpan One(string name) => Assert.Single(spans, span => names[span.Id] == name);
        var invoice = One("Process invoice").Attributes;
        Assert.Equal(("INV-1042", 129.95, true), (invoice["invoice.id"], invoice["invoice.amount"], invoice["invoice.approved"]));
        Assert.Equal(1L, One("Process name").Attributes["invoices.processed"]);
        var lookup = One("Look up supplier");
        Assert.Equal(3, lookup.Kind);
        Assert.Equal(["exception", "Local list used"], lookup.Events.Select(item => item.Get<string>("name")));
        Assert.Equal("System.TimeoutException", lookup.Events[0].Attributes[Names.ExceptionType]);
        Assert.Equal(3L, lookup.Events[1].Attributes["supplier.list.age_days"]);
        Assert.Single(One("Call the service").Events);
    }
}
