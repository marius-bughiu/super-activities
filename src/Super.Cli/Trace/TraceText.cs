using System.Globalization;

namespace Super.Cli.Trace;

/// <summary>The report for a person at a terminal. It shows the same text as the JSON.</summary>
internal static class TraceText
{
    internal static void Write(TraceReport report, TextWriter output)
    {
        if (report.Job is { } job)
        {
            output.WriteLine($"{job.Process ?? "Job"} {job.Version}".TrimEnd() + $"  {report.JobKey}");
            output.WriteLine($"{job.Outcome}  {Time(job.Start)}  {Span(job.DurationMs)}  {job.ActivitiesFound} activities found" +
                (job.ActivitiesExecuted is { } executed ? $", {executed.ToString(CultureInfo.InvariantCulture)} executed" : ""));
        }
        foreach (var fault in report.Faults) Write(fault, output);
        if (report.Activities.Count > 0)
        {
            output.WriteLine();
            output.WriteLine(report.View switch { "failure" => "Before the fault", "slowest" => "Slowest by their own time", _ => "Activities" });
            foreach (var item in report.Activities)
                output.WriteLine($"  {Time(item.Start)}  {item.State,-9}  {Span(item.DurationMs),10}  {Span(item.OwnMs),10}  {item.Name} ({item.Type}){Place(item.Location)}");
        }
        if (report.Groups is { } groups)
        {
            output.WriteLine();
            output.WriteLine("All activities by name");
            foreach (var group in groups)
                output.WriteLine($"  {group.Count,7} x  {group.Failed,5} failed  {Span(group.TotalMs),10}  {group.Name} ({group.Type})");
        }
        if (report.Notes.Count > 0) output.WriteLine();
        foreach (string note in report.Notes) output.WriteLine($"Note: {note}");
    }

    private static void Write(TraceReport.Fault fault, TextWriter output)
    {
        output.WriteLine();
        string handled = fault.Handled switch { true => "handled", false => "not handled", null => "handling unknown" };
        output.WriteLine($"{fault.Exception ?? "Exception not recorded"}  {handled}{(fault.Kind == null ? "" : "  " + fault.Kind)}");
        void Line(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value)) output.WriteLine($"  {name,-11}{value}");
        }
        Line("Message", fault.Message);
        Line("Activity", $"{fault.Activity ?? "unknown"} ({fault.ActivityType ?? "unknown"})");
        Line("File", fault.Location.File + (fault.Location.Line is { } line ? $":{line}" : ""));
        Line("IdRef", fault.Location.IdRef);
        Line("Basis", fault.Location.Basis switch
        {
            TraceLocation.Confirmed => "confirmed. The run recorded this IdRef, and one activity of the project fits.",
            TraceLocation.Recorded => "recorded. The run recorded the IdRef. The file is not confirmed.",
            TraceLocation.Matched => "matched by name and type, not proven",
            _ => "unknown"
        });
        foreach (string candidate in fault.Location.Candidates ?? []) Line("Candidate", candidate);
        Line("Breakpoint", fault.Breakpoint);
        Line("Path", string.Join(" > ", fault.Path));
        foreach (var cause in fault.Causes) Line("Caused by", $"{cause.Type}  {cause.Message}".TrimEnd());
        foreach (var (name, value) in fault.Values) Line("Value", $"{name} = {value}");
    }

    private static string Place(TraceLocation? location) => location is not { IdRef: not null } ? "" :
        $"  {location.File}{(location.File == null ? "" : " ")}{location.IdRef} {location.Basis}";

    private static string Time(DateTimeOffset? time) => time?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) ?? "no time";

    private static string Span(double? milliseconds) => milliseconds is not { } ms ? "-" : ms < 1000
        ? ms.ToString("0", CultureInfo.InvariantCulture) + " ms" : (ms / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " s";
}
