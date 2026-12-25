using System.Text.RegularExpressions;
using Super.Cli.Trace;
using Xunit;

namespace Super.Cli.Tests.Trace;

public sealed class TraceReportTests : IDisposable
{
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory("super-trace-");
    private const string Sequence = "System.Activities.Statements.Sequence";

    public TraceReportTests() => File.WriteAllText(Path.Combine(_project.FullName, "project.json"), "{}");

    public void Dispose() => _project.Delete(recursive: true);

    private void Workflow(string file, params string[] activities) => File.WriteAllText(Path.Combine(_project.FullName, file), $"""
        <Activity x:Class="W" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
            xmlns:v="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation"><Sequence DisplayName="Root {file}">{string.Concat(activities)}</Sequence></Activity>
        """);

    [Fact]
    public void FieldNamesAreInTheTelemetryReference()
    {
        string page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "telemetry", "1.2.0.md"));
        var names = typeof(Names).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .Where(field => field.IsLiteral && field.Name != nameof(Names.Prefix)).Select(field => (string)field.GetRawConstantValue()!).ToArray();
        Assert.True(names.Length > 15);
        Assert.All(names, name => Assert.True(page.Contains(name.TrimEnd('.')) || page.Contains(name.Replace(Names.Prefix, "").TrimEnd('.')), name));
    }

    [Theory]
    [InlineData("get", TraceReport.DefaultSize)]
    [InlineData("get", TraceReport.LeastSize)]
    [InlineData("failure", TraceReport.LeastSize)]
    [InlineData("slowest", TraceReport.LeastSize)]
    public void AJobWithTenThousandActivitiesFits(string view, int size)
    {
        // An emoji takes the most bytes in JSON.
        string wide = string.Concat(Enumerable.Repeat("\U0001F600", 200));
        var spans = new List<TraceSpan> { new("job", null, "P", TraceData.Start, 60_000, true, new Dictionary<string, string>
            { [Names.RunOutcome] = "Faulted", [Names.ServiceName] = wide, [Names.ServiceVersion] = wide }) { IsJob = true } };
        for (int i = 0; i < 10_000; i++)
            spans.Add(new($"s{i}", "job", i == 5000 ? "The failed one" : $"Step {i % 40} {wide}", TraceData.Start.AddMilliseconds(i), i % 100, i == 5000,
                new Dictionary<string, string> { [Names.ActivityClrType] = Sequence, [Names.ActivityState] = i == 5000 ? "Faulted" : "Closed" }));
        var faults = Enumerable.Range(0, 30).Select(i => new TraceFault(TraceData.Start.AddSeconds(i), "s5000", wide, wide, false, wide)
        {
            Activity = wide, ActivityType = wide, WorkflowFile = wide, IdRef = wide, Causes = [(wide, wide), (wide, wide)],
            Values = Enumerable.Range(0, 32).Select(n => new KeyValuePair<string, string>($"in_{n}", wide)).ToArray()
        }).ToArray();

        var report = TraceReport.Create(view, TraceData.JobKey, "test", new(spans, faults, true, []), null, size, top: 100);

        Assert.InRange(report.ToAscii().Length, 1, size);
        Assert.InRange(report.ToJson().Length, 1, report.ToAscii().Length);
        Assert.Equal(10_000, report.Job!.ActivitiesFound);
        Assert.True(report.Omitted.Activities > 0);
        Assert.Contains(report.Notes, note => note.Contains("left out"));
        if (view != "slowest")
        {
            Assert.Equal(30, report.Faults.Count + report.Omitted.Faults);
            Assert.Contains(report.Notes, note => note.StartsWith($"{report.Omitted.Faults} of 30 faults are left out."));
            Assert.Equal(report.Faults[0].Values.Count == 0, report.Notes.Any(note => note.StartsWith("The faults are shortened")));
        }
        if (view == "get") Assert.Equal(10_000, report.Activities.Count + report.Omitted.Activities);
    }

    private static TraceReport Faults(int faults, int values, int size = TraceReport.DefaultSize, char fill = 'v') => TraceReport.Create("failure", TraceData.JobKey, "test",
        new([], Enumerable.Range(0, faults).Select(i => new TraceFault(TraceData.Start.AddSeconds(i), null, "E", new string('m', 400), false, null)
        {
            Path = [new string('p', 190)], Causes = [("C", new string('c', 400))],
            Values = Enumerable.Range(0, values).Select(n => new KeyValuePair<string, string>($"in_{n}", new string(fill, 190))).ToArray()
        }).ToArray(), true, []), null, size);

    private static string Text(TraceReport report)
    {
        using var output = new StringWriter();
        TraceText.Write(report, output);
        return output.ToString();
    }

    [Theory]
    [InlineData(25, 0, "Note: 5 of 25 faults are left out.", "values are left out")]
    [InlineData(1, 42, "Note: 10 argument or variable values are left out.", "faults are left out")]
    [InlineData(1, 32, "Value      in_31", "left out")]
    public void TheTextNamesWhatIsLeftOut(int faults, int values, string expected, string absent)
    {
        string text = Text(Faults(faults, values));
        Assert.Contains(expected, text);
        Assert.DoesNotContain(absent, text);
    }

    [Fact]
    public void AShortenedFaultSaysSo()
    {
        var report = Faults(1, 60, TraceReport.LeastSize, '\u8acb');
        Assert.Empty(report.Faults[0].Values);
        Assert.Contains("Note: The faults are shortened because of --max-output. Their path, causes, values and candidates are left out.", Text(report));
    }

    [Fact]
    public void AnArgumentAndAVariableWithOneNameAreCounted()
    {
        var fault = new TraceFault(TraceData.Start, null, "E", null, false, null) { Values = [new("Total", "1"), new("Total", "2")] };
        Assert.Contains("Note: 1 argument or variable values are left out.", Text(TraceReport.Create("failure", TraceData.JobKey, "test", new([], [fault], true, []), null, TraceReport.DefaultSize)));
    }

    [Fact]
    public void AFailedActivityStaysInASummary()
    {
        var spans = Enumerable.Range(0, 10_000).Select(i => new TraceSpan($"s{i}", null, $"Step {i % 4}", TraceData.Start.AddMilliseconds(i), i == 5000 ? 0 : 5, i == 5000,
            new Dictionary<string, string> { [Names.ActivityClrType] = Sequence, [Names.ActivityState] = i == 5000 ? "Faulted" : "Closed" })).ToArray();
        var report = TraceReport.Create("get", TraceData.JobKey, "test", new(spans, [], true, []), null, TraceReport.LeastSize);
        Assert.Contains(report.Activities, item => item.State == "Faulted");
        Assert.Equal(10_000, report.Groups!.Sum(group => group.Count));
        // Without the record of the job its outcome is unknown, which is no success.
        Assert.Equal(3, report.ExitCode);
    }

    [Fact]
    public void ANameInTwoPlacesIsAmbiguous()
    {
        Workflow("A.xaml", """<Delay DisplayName="Wait" v:WorkflowViewState.IdRef="Delay_1" />""");
        Workflow("B.xaml", """<Delay DisplayName="Wait" v:WorkflowViewState.IdRef="Delay_1" />""", """<Delay v:WorkflowViewState.IdRef="Delay_2" />""");
        var index = new ProjectIndex(_project.FullName);

        var named = index.Find("Wait", "System.Activities.Statements.Delay", null, "A.xaml");
        Assert.Equal((TraceLocation.Unknown, null, null), (named.Basis, named.File, named.IdRef));
        Assert.Equal(2, named.Candidates!.Count);
        Assert.Null(named.Breakpoint);

        // Copied files repeat IdRefs, so the recorded one does not prove the file.
        var recorded = index.Find("Wait", "System.Activities.Statements.Delay", "Delay_1", "A.xaml");
        Assert.Equal((TraceLocation.Recorded, null), (recorded.Basis, recorded.Breakpoint));

        // Without a name in the file the runtime uses the type.
        Assert.Equal((TraceLocation.Confirmed, "B.xaml"), index.Find("Delay", "System.Activities.Statements.Delay", "Delay_2", null) is var found ? (found.Basis, found.File) : default);
        // The same IdRef on another type belongs to another version of the project.
        Assert.Equal(TraceLocation.Recorded, index.Find("Wait", Sequence, "Delay_1", null).Basis);
    }

    [Fact]
    public void AnUnreadableWorkflowPreventsAConfirmation()
    {
        Workflow("A.xaml", """<Delay DisplayName="Wait" v:WorkflowViewState.IdRef="Delay_1" />""");
        File.WriteAllText(Path.Combine(_project.FullName, "Broken.xaml"), "<Activity>");
        var index = new ProjectIndex(_project.FullName);
        Assert.Equal(1, index.Unreadable);
        Assert.Equal(TraceLocation.Recorded, index.Find("Wait", "System.Activities.Statements.Delay", "Delay_1", "A.xaml").Basis);
    }

    [Theory]
    [InlineData("A.xaml", "x,state=Off", false)]
    [InlineData("A'; rm.xaml", "Throw_1", false)]
    [InlineData("Sub Folder/A.xaml", "ForEach`1_2", true)]
    public void ABreakpointHoldsSafeTextOnly(string file, string idRef, bool offered) =>
        Assert.Equal(offered, new TraceLocation(file, 1, idRef, TraceLocation.Confirmed).Breakpoint != null);

    [Theory]
    [InlineData("in_Password", "plain", "[redacted]")]
    [InlineData("in_Data", """{"a":[{"Secret":{"b":1}}],"c":"d"}""", """{"a":[{"Secret":"[redacted]"}],"c":"d"}""")]
    [InlineData("in_Data", """{"a":1,"token":"plai""", "[redacted]")]
    [InlineData("in_Data", "Server=x;Password=plain;", "Server=x;Password=[redacted];")]
    [InlineData("in_Data", "line\u001b[31m\nnext\u202e", "line?[31m next?")]
    [InlineData("in_Pair", "[Password, plain]", "[redacted]")]
    [InlineData("in_Data", """{"body":"{\"token\":\"plain\",\"id\":7}"}""", """{"body":"{\"token\":\"[redacted]\",\"id\":7}"}""")]
    [InlineData("in_Data", """[{"Name":"Password","Value":"plain"},{"Name":"City","Value":"Cluj"}]""", """[{"Name":"Password","Value":"[redacted]"},{"Name":"City","Value":"Cluj"}]""")]
    public void ValuesAreFilteredAgain(string name, string value, string expected) => Assert.Equal(expected, SafeText.Value(name, value));

    [Theory]
    [InlineData("""{"error":"denied","password":"plain"}""", """{"error":"denied","password":"[redacted]"}""")]
    [InlineData("""HTTP 400: {"password" : "pl\"ain", "id": 7}""", """HTTP 400: {"password" : "[redacted]", "id": 7}""")]
    [InlineData("""HTTP 400: {"pin_token":123,"id":7}""", """HTTP 400: {"pin_token":"[redacted]","id":7}""")]
    [InlineData("""HTTP 400: {"id":7,"credentials":{"user":"a","word":"plain"}}""", """HTTP 400: {"id":7,"credentials":"[redacted]" """)]
    [InlineData("""Body "{\"id\":7,\"password\":\"plain\"}" refused""", """Body "{\"id\":7,\"password\":"[redacted]" """)]
    [InlineData("""HTTP 400: {"p\u0061ssword":"plain"}""", """HTTP 400: {"p\u0061ssword":"[redacted]"}""")]
    [InlineData("""{"id":7,"password":"plai""", "[redacted]")]
    [InlineData("{ Password = plain }", "[redacted]")]
    // Ordinary text about a token stays.
    [InlineData("[Token] The token has expired.", "[Token] The token has expired.")]
    [InlineData("""The "key" column is missing.""", """The "key" column is missing.""")]
    public void MessagesAreFilteredAgain(string text, string expected) => Assert.Equal(expected.TrimEnd(), SafeText.Of(text));

    [Fact]
    public void LongTextWithoutAnEndIsReadQuickly()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (string part in new[] { "\\", "\"", "\"a\\", "[", "{\"a\":", " ", "\"key\":" })
            Assert.NotNull(SafeText.Of("x" + string.Concat(Enumerable.Repeat(part, 900_000 / part.Length))));
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 30);
    }

    [Theory]
    [InlineData("--backend", "tempo", "--source", "http://traces.example.com")]
    [InlineData("--backend", "tempo", "--source", "https://user:synthetic-key@traces.example.com")]
    [InlineData("--backend", "snapshots", "--source", "/does/not/exist")]
    [InlineData("--backend", "splunk", "--source", "x")]
    [InlineData("--source", "x")]
    [InlineData("--backend", "tempo")]
    [InlineData("--backend", "jaeger", "--source", "https://traces.example.com", "--tenant", "x")]
    [InlineData("--backend", "jaeger", "--source", "https://traces.example.com", "--max-output", "5")]
    public async Task InvalidSettingsNeverStart(params string[] options)
    {
        var (code, output, error) = await TraceData.RunAsync(["get", "--job-key", TraceData.Job, .. options]);
        Assert.Equal((2, ""), (code, output));
        Assert.Matches(new Regex(@"^\S.+\.", RegexOptions.Singleline), error);
        Assert.DoesNotContain("synthetic-key", error);
    }

    [Theory]
    [InlineData("813bc423dc9541969094f0dca4d57a4e")]
    [InlineData("\" | take 1")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task TheJobKeyMustBeAGuid(string key)
    {
        var (code, _, error) = await TraceData.RunAsync(["get", "--job-key", key, "--backend", "snapshots", "--source", TraceData.Snapshots]);
        Assert.Equal(2, code);
        Assert.Contains("a GUID such as", error);
    }
}
