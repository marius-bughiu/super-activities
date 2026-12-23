using System.Activities;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using Super.Extensions;
using Xunit;
using Names = Super.Extensions.TelemetryConventions;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.OpenTelemetry.Activities.Tests;

public sealed class SampleTests
{
    private static string Sample(string file) => Path.Combine(AppContext.BaseDirectory, "Sample", file);

    [Fact]
    public void TheSampleSendsTheTraceInItsReadme() =>
        AssertTrace(ActivityXamlServices.Load(Sample("Main.xaml"), new ActivityXamlServicesSettings { CompileExpressions = true }),
            tree: 1, "System.TimeoutException");

    [Fact]
    public void AFailureThatNothingHandlesSendsTheSecondTrace()
    {
        var workflow = (DynamicActivity)ActivityXamlServices.Load(Sample("Main.xaml"));
        var load = workflow.Implementation;
        workflow.Implementation = () =>
        {
            var root = load();
            var attempt = (TryCatch)((Parallel)((Sequence)root).Activities[1]).Branches[1];
            // The step in the README, without a second run of the Visual Basic compiler.
            ((Throw)attempt.Try).Exception = new InArgument<Exception>(_ => new InvalidOperationException("Synthetic failure"));
            return root;
        };
        AssertTrace(workflow, tree: 2, "System.InvalidOperationException");
    }

    private static void AssertTrace(Activity workflow, int tree, string exception)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        // The sample uses the default selection.
        job.Settings.Remove(SuperExtensionsSettingKeys.VolumePolicy);
        // A published process compiles the file to a class with this name.
        workflow.DisplayName = "Main";
        var error = Record.Exception(() => job.Run(workflow));

        var expected = Tree(Sample("README.md"), tree).ToArray();
        Assert.Equal(expected[0].Failed ? exception : null, error?.GetType().FullName);
        var spans = receiver.Spans;
        var names = spans.ToDictionary(span => span.Id, span => span.ParentId == null ? "Process name" : span.Name);
        Assert.Equal(expected.Order(), spans.Select(span =>
            (span.ParentId == null ? "" : names[span.ParentId], names[span.Id], span.Status == 2)).Order());
        var source = Assert.Single(spans, span => span.Events.Length > 0);
        Assert.Equal("Call the price service", source.Name);
        Assert.Equal(exception, Assert.Single(source.Events).Attributes[Names.ExceptionType]);
    }

    /// <summary>The parent, name and failure of each line in one of the README's trees.</summary>
    internal static IEnumerable<(string Parent, string Name, bool Failed)> Tree(string readme, int index)
    {
        const string error = " (Error)";
        var path = new List<string>();
        foreach (var line in File.ReadAllText(readme).ReplaceLineEndings("\n")
            .Split("```text\n")[index].Split("\n```")[0].Split('\n'))
        {
            var name = line.TrimStart();
            int depth = (line.Length - name.Length) / 2;
            path.RemoveRange(depth, path.Count - depth);
            path.Add(name.Replace(error, ""));
            yield return (depth == 0 ? "" : path[depth - 1], path[depth], name.EndsWith(error, StringComparison.Ordinal));
        }
    }
}
