using System.Text;
using System.Text.Json;

namespace Super.Cli.Trace;

/// <summary>
/// Failure snapshots in a local folder. They describe a failure exactly, but hold only the last activities before it
/// and not how these are nested.
/// </summary>
internal sealed class SnapshotFolder(string folder) : ITraceBackend
{
    /// <summary>The writer stays below 16 MiB.</summary>
    private const long MaxFile = 17 * 1024 * 1024;
    private const int MaxFiles = 10_000;

    public async Task<JobTrace> ReadAsync(Guid job, CancellationToken token)
    {
        SourceFile.RequireOrdinaryPath(folder);
        byte[] key = Encoding.ASCII.GetBytes(job.ToString("D"));
        var found = new List<(DateTimeOffset Time, JobTrace Trace)>();
        int unreadable = 0;
        var files = Directory.EnumerateFiles(folder, "*.json", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false })
            .Take(MaxFiles + 1).ToArray();
        foreach (string file in files.Take(MaxFiles))
        {
            try
            {
                if (new FileInfo(file).Length > MaxFile) { unreadable++; continue; }
                byte[] bytes = await File.ReadAllBytesAsync(file, token);
                if (bytes.AsSpan().IndexOf(key) < 0) continue;
                using var document = JsonDocument.Parse(bytes);
                var root = document.RootElement;
                if (root.Text("type") != "io.github.marius_bughiu.super.diagnostics.failure" || root.Text("jobId") != job.ToString("D")) continue;
                if (root.Text("schemaVersion")?.StartsWith("1.", StringComparison.Ordinal) != true) { unreadable++; continue; }
                found.Add((Json.Time(root.Text("eventTime")) ?? default, Read(root)));
            }
            // The writer deletes old files at any time.
            catch (FileNotFoundException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { unreadable++; }
        }

        var notes = found.SelectMany(item => item.Trace.Notes).Distinct().ToList();
        if (unreadable > 0) notes.Add($"{unreadable} files could not be read as failure snapshots.");
        if (files.Length > MaxFiles) notes.Add($"The folder has more than {MaxFiles} files. Some were not read.");
        // A later snapshot of the same run repeats the earlier activities.
        var ordered = found.OrderByDescending(item => item.Time).ToArray();
        return new(ordered.SelectMany(item => item.Trace.Spans).DistinctBy(span => span.Id).ToArray(),
            ordered.SelectMany(item => item.Trace.Faults).ToArray(), unreadable == 0 && files.Length <= MaxFiles, notes);
    }

    private static JobTrace Read(JsonElement root)
    {
        string run = root.Text("workflowInstanceId") ?? "";
        bool failed = root.Text("reason") is "unhandled" or "faulted";
        var notes = new List<string> { "A snapshot does not store how activities are nested. The time of an activity includes the activities inside it." };
        var recorder = root.Get("flightRecorder");
        if (failed) notes.Add("A snapshot describes one workflow run. If another workflow of the job started this run, it can have handled the failure. Compare with the state of the job in Orchestrator.");
        if (recorder.Number("dropped") > 0) notes.Add("The recorder kept the last activities only. Earlier ones are missing.");
        if (root.Text("truncated") == "true") notes.Add("The snapshot leaves out details because of its limits.");

        var spans = new Dictionary<string, TraceSpan>(StringComparer.Ordinal);
        DateTimeOffset? first = null;
        foreach (var step in recorder.Items("transitions"))
        {
            string id = $"{run}/{step.Text("instanceId")}", state = step.Text("state") ?? "";
            var time = Json.Time(step.Text("eventTime"));
            first ??= time;
            double? duration = step.Number("durationMs");
            spans.TryGetValue(id, out var started);
            spans[id] = new(id, null, step.Text("displayName") ?? "", started?.Start ?? (time is { } end && duration is { } ms ? end.AddMilliseconds(-ms) : time),
                duration, state == "Faulted", new Dictionary<string, string> { [Names.ActivityClrType] = step.Text("activityType") ?? "", [Names.ActivityState] = state })
                { IdRef = step.Text("idRef") };
        }

        var frames = root.Items("activityPath").ToArray();
        var source = frames.LastOrDefault();
        string? file = source.Text("workflowFile");
        var about = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in new[] { (Names.ServiceName, root.Text("processName")), (Names.ServiceVersion, root.Text("processVersion")),
            (Names.WorkflowFile, file), (Names.RunOutcome, failed ? "Faulted" : TraceReport.Unknown) })
            if (value != null) about[name] = value;
        spans[run] = new(run, null, root.Text("processName") ?? "", first, null, failed, about) { IsJob = true };

        if (root.Text("sourceStatus") is not "available") notes.Add("The snapshot does not say where the fault started. The privacy rules of the run or a later configuration removed it.");
        var causes = root.Items("exceptions").Select(item => (Type: item.Text("type"), Message: item.Text("message"))).ToArray();
        var fault = new TraceFault(Json.Time(root.Text("eventTime")), $"{run}/{source.Text("instanceId")}", causes.FirstOrDefault().Type, causes.FirstOrDefault().Message,
            failed ? false : null, null)
        {
            Activity = source.Text("displayName"),
            ActivityType = source.Text("activityType"),
            IdRef = source.Text("idRef"),
            WorkflowFile = file,
            Path = frames.Select(frame => frame.Text("displayName") ?? "").ToArray(),
            Causes = causes.Skip(1).ToArray(),
            Values = new[] { "arguments", "variables" }.SelectMany(name => root.Get(name) is { ValueKind: JsonValueKind.Object } values
                ? values.EnumerateObject().Select(item => new KeyValuePair<string, string>(item.Name, item.Value.Value() ?? "")) : []).ToArray()
        };
        return new(spans.Values.ToArray(), [fault], true, notes);
    }
}
