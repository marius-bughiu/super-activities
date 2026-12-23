using System.Activities.XamlIntegration;
using Super.Extensions;
using Xunit;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.OpenTelemetry.Activities.Tests;

public sealed class SampleTests
{
    private static string Sample(string file) => Path.Combine(AppContext.BaseDirectory, "Sample", file);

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

        var spans = receiver.Spans;
        var names = spans.ToDictionary(span => span.Id, span => span.ParentId == null ? "Process name" : span.Name);
        Assert.Equal(Tree().Order(), spans.Select(span =>
            (span.ParentId == null ? "" : names[span.ParentId], names[span.Id], span.Status == 2)).Order());
        var fault = Assert.Single(spans.SelectMany(span => span.Events));
        Assert.Equal("System.TimeoutException", fault.Attributes[Names.ExceptionType]);
    }

    /// <summary>The parent, name and failure of each line in the README's tree.</summary>
    private static IEnumerable<(string Parent, string Name, bool Failed)> Tree()
    {
        const string error = " (Error)";
        var path = new List<string>();
        foreach (var line in File.ReadAllText(Sample("README.md")).ReplaceLineEndings("\n")
            .Split("```text\n")[1].Split("\n```")[0].Split('\n'))
        {
            var name = line.TrimStart();
            int depth = (line.Length - name.Length) / 2;
            path.RemoveRange(depth, path.Count - depth);
            path.Add(name.Replace(error, ""));
            yield return (depth == 0 ? "" : path[depth - 1], path[depth], name.EndsWith(error, StringComparison.Ordinal));
        }
    }
}
