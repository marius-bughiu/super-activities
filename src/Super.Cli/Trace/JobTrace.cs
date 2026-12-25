using System.Globalization;
using System.Text.Json;

namespace Super.Cli.Trace;

/// <summary>Reads what one place stored about a job. Implementations only read.</summary>
internal interface ITraceBackend
{
    Task<JobTrace> ReadAsync(Guid job, CancellationToken token);
}

/// <summary>Everything found about a job, as it was stored. TraceReport filters the text before anybody sees it. It is not complete if the place has or may have more.</summary>
internal sealed record JobTrace(IReadOnlyList<TraceSpan> Spans, IReadOnlyList<TraceFault> Faults, bool Complete, IReadOnlyList<string> Notes)
{
    internal static readonly JobTrace Empty = new([], [], true, []);
}

/// <summary>One part of a job, or one activity.</summary>
internal sealed record TraceSpan(string Id, string? Parent, string Name, DateTimeOffset? Start, double? DurationMs, bool Failed,
    IReadOnlyDictionary<string, string> Attributes)
{
    internal bool IsJob { get; init; }
    /// <summary>The designer ID, if the run recorded it. Telemetry has none.</summary>
    internal string? IdRef { get; init; }

    internal string? Type => Attributes.GetValueOrDefault(Names.ActivityClrType) ?? Attributes.GetValueOrDefault(Names.ActivityType);
    internal string? State => Attributes.GetValueOrDefault(IsJob ? Names.RunOutcome : Names.ActivityState);
}

/// <summary>An exception at the activity where it started.</summary>
internal sealed record TraceFault(DateTimeOffset? Time, string? Span, string? Type, string? Message, bool? Handled, string? Kind)
{
    internal string? Activity { get; init; }
    internal string? ActivityType { get; init; }
    internal string? IdRef { get; init; }
    /// <summary>File name of the workflow that the run started with. The activity can be in a file that it invoked.</summary>
    internal string? WorkflowFile { get; init; }
    /// <summary>Display names from the outermost activity to this one.</summary>
    internal IReadOnlyList<string> Path { get; init; } = [];
    internal IReadOnlyList<(string? Type, string? Message)> Causes { get; init; } = [];
    internal IReadOnlyList<KeyValuePair<string, string>> Values { get; init; } = [];
}

/// <summary>Names from docs/telemetry/1.2.0.md. A test compares them with that page.</summary>
internal static class Names
{
    internal const string Prefix = "io.github.marius_bughiu.super.";
    internal const string JobKey = Prefix + "job.key";
    internal const string WorkflowInstance = Prefix + "workflow.instance.id";
    internal const string WorkflowFile = Prefix + "workflow.file";
    internal const string RunOutcome = Prefix + "run.outcome";
    internal const string RunExecuted = Prefix + "run.activities.executed";
    internal const string RunFaulted = Prefix + "run.activities.faulted";
    internal const string RunCanceled = Prefix + "run.activities.canceled";
    internal const string RunHandled = Prefix + "run.exceptions.handled";
    internal const string RunUnhandled = Prefix + "run.exceptions.unhandled";
    internal const string ActivityType = Prefix + "activity.type";
    internal const string ActivityClrType = Prefix + "activity.clr_type";
    internal const string ActivityInstance = Prefix + "activity.instance.id";
    internal const string ActivityName = Prefix + "activity.display_name";
    internal const string ActivityState = Prefix + "activity.state";
    internal const string Argument = Prefix + "activity.argument.";
    internal const string Length = ".length";
    internal const string FaultKind = Prefix + "fault.kind";
    internal const string FaultHandled = Prefix + "fault.handled";
    internal const string ServiceName = "service.name";
    internal const string ServiceVersion = "service.version";
    internal const string ExceptionType = "exception.type";
    internal const string ExceptionMessage = "exception.message";
    internal const string ErrorType = "error.type";

    internal static bool? Flag(IReadOnlyDictionary<string, string> attributes, string name) =>
        bool.TryParse(attributes.GetValueOrDefault(name), out bool value) ? value : null;

    /// <summary>In Application Insights a shortened value has its original length next to it, which is no argument.</summary>
    internal static KeyValuePair<string, string>[] Arguments(IReadOnlyDictionary<string, string> attributes) =>
        attributes.Where(item => item.Key.StartsWith(Argument, StringComparison.Ordinal) &&
                !(item.Key.EndsWith(Length, StringComparison.Ordinal) && attributes.ContainsKey(item.Key[..^Length.Length])))
            .Select(item => new KeyValuePair<string, string>(item.Key[Argument.Length..], item.Value)).ToArray();
}

/// <summary>Answers of servers and files of others can have any shape. A missing or different value is null.</summary>
internal static class Json
{
    internal static JsonElement Get(this JsonElement owner, string name) => Shared.ManifestEntries.Property(owner, name);

    internal static JsonElement.ArrayEnumerator Items(this JsonElement owner, string name) =>
        owner.Get(name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray() : default;

    /// <summary>Text, a number or a Boolean as text. Protocol Buffers write 64-bit numbers as strings.</summary>
    internal static string? Value(this JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    internal static string? Text(this JsonElement owner, string name) => owner.Get(name).Value();

    internal static double? Number(this JsonElement owner, string name) => Number(owner.Text(name));

    internal static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) ? number : null;

    internal static DateTimeOffset? Time(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) ? time : null;
}
