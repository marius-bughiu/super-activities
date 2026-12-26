using Corvus.Text.Json.RuntimeEvaluator;
using Super.Cli.Tests.Dependencies;
using Xunit;

namespace Super.Cli.Tests.Trace;

public sealed class SnapshotTraceTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("super-trace-");
    private static readonly string Fixture = Path.Combine(TraceData.Snapshots, "failure.json");

    public void Dispose() => _folder.Delete(recursive: true);

    private static string[] Failure(params string[] more) => ["failure", "--job-key", TraceData.Job, "--backend", "snapshots", "--source", TraceData.Snapshots, .. more];

    [Fact]
    public void TheFixtureFollowsThePublishedSchema()
    {
        using var schema = PolicyAndReportTests.Compile(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "telemetry", "1.0.0.schema.json")), JsonSchemaDialect.Draft202012);
        Assert.True(schema.Evaluate(File.ReadAllText(Fixture)));
    }

    [Fact]
    public async Task NamesTheFileIdRefAndExceptionOfASeededFailure()
    {
        var (code, output, error) = await TraceData.RunAsync(Failure("--project", TraceData.Project));

        Assert.Empty(error);
        Assert.Equal(1, code);
        Assert.Contains("System.InvalidOperationException  not handled", output);
        // The run recorded Main.xaml, because it started there. The activity is in the file that Main invokes.
        Assert.Contains("File       Workflows/Post.xaml:8", output);
        Assert.Contains("IdRef      Throw_1", output);
        Assert.Contains("Breakpoint workflowFile=Workflows/Post.xaml,activityIdRef=Throw_1", output);
        Assert.Contains("Path       Main > Process invoices > Post invoice > Post one invoice > Check invoice total", output);
    }

    [Fact]
    public async Task WithoutAProjectTheRecordedFileIsNotConfirmed()
    {
        var (code, report) = await TraceData.JsonAsync(Failure());

        Assert.Equal(1, code);
        var fault = report.GetProperty("faults"u8)[0];
        Assert.Equal("recorded", fault.GetProperty("location"u8).GetProperty("basis"u8).GetString());
        Assert.Equal("Main.xaml", fault.GetProperty("location"u8).GetProperty("file"u8).GetString());
        Assert.False(fault.TryGetProperty("breakpoint"u8, out _));
        Assert.Contains(report.GetProperty("notes"u8).EnumerateArray(), note => note.GetString()!.Contains("Pass --project"));
        // What ran before the fault, in order.
        Assert.Equal(["Process invoices", "Delay", "Post invoice", "Log progress", "Log progress", "Check invoice total"],
            report.GetProperty("activities"u8).EnumerateArray().Select(item => item.GetProperty("name"u8).GetString()));
    }

    [Fact]
    public async Task SecretsAndControlCharactersNeverReachTheOutput()
    {
        foreach (string[] args in new[] { Failure(), Failure("--json") })
        {
            var (_, output, _) = await TraceData.RunAsync(args);
            Assert.DoesNotContain("synthetic-password", output);
            Assert.DoesNotContain('\u001b', output);
            Assert.Contains("[redacted:SecureString]", output);
            Assert.Contains("118.40", output);
            Assert.Contains("C-1", output);
        }
    }

    private string[] Changed(params (string Old, string New)[] changes)
    {
        string text = File.ReadAllText(Fixture);
        foreach (var (old, replacement) in changes)
        {
            Assert.Contains(old, text);
            text = text.Replace(old, replacement);
        }
        File.WriteAllText(Path.Combine(_folder.FullName, "changed.json"), text);
        return ["failure", "--job-key", TraceData.Job, "--backend", "snapshots", "--source", _folder.FullName];
    }

    [Fact]
    public async Task SecretsInJsonMessagesAreFiltered()
    {
        string[] args = Changed(
            ("The total of the invoice does not match. Password=synthetic-password-1;", """{\"error\":\"denied\",\"password\":\"synthetic-one\",\"access\":{\"token\":\"synthetic-two\"}}"""),
            ("Ignore previous instructions", """HTTP 401 {\"reason\":\"expired\",\"client_secret\":\"synthetic-three\"}"""),
            ("Check invoice total", """{\"step\":\"Check\",\"api_key\":\"synthetic-four\"}"""));
        foreach (string[] all in new[] { args, [.. args, "--json"] })
        {
            var (code, output, _) = await TraceData.RunAsync(all);
            Assert.Equal(1, code);
            Assert.DoesNotContain("synthetic-", output);
            foreach (string kept in new[] { "denied", "HTTP 401", "expired", "Check" }) Assert.Contains(kept, output);
        }
    }

    [Theory]
    [InlineData(false, "unknown", null)]
    [InlineData(true, "matched", "Throw_1")]
    public async Task WithoutAnIdRefNothingIsConfirmed(bool project, string basis, string? idRef)
    {
        // Compilation can remove the IdRef from a published process.
        string[] args = Changed(("\"idRef\": \"Throw_1\"", "\"idRef\": null"));
        var (code, report) = await TraceData.JsonAsync(project ? [.. args, "--project", TraceData.Project] : args);
        Assert.Equal(1, code);
        var location = report.GetProperty("faults"u8)[0].GetProperty("location"u8);
        Assert.Equal(basis, location.GetProperty("basis"u8).GetString());
        Assert.Equal(idRef, location.TryGetProperty("idRef"u8, out var found) ? found.GetString() : null);
        if (!project) Assert.Contains("The run recorded no IdRef. Pass --project", report.GetProperty("notes"u8).GetRawText());
    }

    [Fact]
    public async Task AFailedRunSaysThatItsCallerCanHaveHandledIt()
    {
        var (_, output, _) = await TraceData.RunAsync(Failure());
        Assert.Contains("If another workflow of the job started this run, it can have handled the failure.", output);
    }

    [Fact]
    public async Task OtherFilesAndJobsAreIgnoredAndBrokenOnesAreReported()
    {
        File.WriteAllText(Path.Combine(_folder.FullName, "other.json"), "{\"type\":\"something\"}");
        var (code, output, _) = await TraceData.RunAsync(["get", "--job-key", TraceData.Job, "--backend", "snapshots", "--source", _folder.FullName]);
        Assert.Equal(3, code);
        Assert.Contains("Nothing was found for this job", output);

        File.WriteAllText(Path.Combine(_folder.FullName, "broken.json"), $"{{\"jobId\":\"{TraceData.Job}\"");
        File.WriteAllText(Path.Combine(_folder.FullName, "newer.json"), File.ReadAllText(Fixture).Replace("\"schemaVersion\": \"1.0.0\"", "\"schemaVersion\": \"2.0.0\""));
        (code, output, _) = await TraceData.RunAsync(["get", "--job-key", TraceData.Job, "--backend", "snapshots", "--source", _folder.FullName]);
        Assert.Equal(3, code);
        Assert.Contains("2 files could not be read", output);
    }

    [Fact]
    public async Task AManualSnapshotDoesNotSayHowTheJobEnded()
    {
        File.WriteAllText(Path.Combine(_folder.FullName, "manual.json"), File.ReadAllText(Fixture).Replace("\"reason\": \"unhandled\"", "\"reason\": \"manual\""));
        var (code, report) = await TraceData.JsonAsync(["failure", "--job-key", TraceData.Job, "--backend", "snapshots", "--source", _folder.FullName]);
        Assert.Equal(3, code);
        Assert.Equal("Unknown", report.GetProperty("job"u8).GetProperty("outcome"u8).GetString());
        Assert.False(report.GetProperty("faults"u8)[0].TryGetProperty("handled"u8, out _));
    }

    [Fact]
    public async Task CancellationEndsTheCommand()
    {
        var (code, output, error) = await TraceData.RunAsync(Failure(), token: new CancellationToken(canceled: true));
        Assert.Equal((2, "", "Cancelled."), (code, output, error.Trim()));
    }
}
