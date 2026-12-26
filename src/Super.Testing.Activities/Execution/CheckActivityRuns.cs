using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Testing.Activities;

/// <summary>What Check Activity Runs expects.</summary>
public enum ActivityRunCheck
{
    /// <summary>The activity ran exactly the given number of times.</summary>
    RanTimes,
    /// <summary>The activity never ran.</summary>
    NeverRan,
    /// <summary>The first run of the activity started before the first run of the other one.</summary>
    RanBefore
}

/// <summary>Checks a flight recording, for example that a step ran once. An incomplete recording never passes.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Checks how often or in which order activities ran, from the JSON of Get Flight Recorder.")]
public sealed class CheckActivityRuns : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Check Activity Runs";
    internal const string RecordingDescription = "JSON output of Get Flight Recorder.";
    internal const string ActivityDescription = "Display name or designer ID of the activity, with the same case.";
    internal const string MatchByDescription = "Find the activity by its display name or by its designer ID (IdRef), such as Sequence_1.";
    internal const string CheckDescription = "Whether the activity ran a number of times, never, or before another one.";
    internal const string TimesDescription = "Expected number of runs for Ran N times. 1 by default.";
    internal const string OtherActivityDescription = "For Ran before, the activity that must start later.";
    internal const string PassedDescription = "True if the check holds. False for an empty or incomplete recording.";
    internal const string RunCountDescription = "How often the activity is in the recording.";
    internal const string MessageDescription = "One sentence with the expected and the actual result, for a test report.";

    /// <summary>Creates the activity with its registered name.</summary>
    public CheckActivityRuns() => DisplayName = DefaultDisplayName;

    /// <summary>JSON of the flight recorder.</summary>
    [RequiredArgument, Description(RecordingDescription)]
    public InArgument<string> Recording { get; set; } = new();

    /// <summary>Display name or designer ID of the activity.</summary>
    [RequiredArgument, Description(ActivityDescription)]
    public InArgument<string> Activity { get; set; } = new();

    /// <summary>How to find the activity. Defaults to the display name.</summary>
    [Description(MatchByDescription)]
    public ActivityMatch MatchBy { get; set; }

    /// <summary>What to check. Defaults to the number of runs.</summary>
    [Description(CheckDescription)]
    public ActivityRunCheck Check { get; set; }

    /// <summary>Expected number of runs. Defaults to 1.</summary>
    [Description(TimesDescription)]
    public InArgument<int> Times { get; set; } = 1;

    /// <summary>The activity that must start later.</summary>
    [Description(OtherActivityDescription)]
    public InArgument<string> OtherActivity { get; set; } = new();

    /// <summary>Whether the check holds.</summary>
    [Description(PassedDescription)]
    public OutArgument<bool> Passed { get; set; } = new();

    /// <summary>Number of recorded runs.</summary>
    [Description(RunCountDescription)]
    public OutArgument<int> RunCount { get; set; } = new();

    /// <summary>The expected and the actual result.</summary>
    [Description(MessageDescription)]
    public OutArgument<string> Message { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        // Read the settings of the recorder only. A new binding in a self-hosted run would start the recording again.
        var redaction = SuperExtensions.TryDispatcherFor(context)?.Policy.Redaction ?? ValueRedaction.ForRun(context);
        var settings = SuperExtensions.StateFor(context).Binding;
        var (passed, count, message) = Evaluate(Recording.Get(context), Activity.Get(context), OtherActivity.Get(context), Times.Get(context),
            name => redaction.Redact(name) != name || settings != null && settings.Scrub(name) != name);
        Passed.Set(context, passed);
        RunCount.Set(context, count);
        Message.Set(context, message);
    }

    private (bool Passed, int Count, string Message) Evaluate(string? json, string name, string? other, int times, Func<string, bool> hidden)
    {
        if (times < 0) throw new ArgumentOutOfRangeException(nameof(Times), "Use zero or more.");
        // Get Flight Recorder returns no text while the recorder is off. "Never ran" must not pass then.
        if (string.IsNullOrEmpty(json))
            return (false, 0, "There is no recording. Install M.Super.Diagnostics.Activities, put Super Initialize first and turn on the test profile.");
        var recording = ActivityRecording.Parse(json);
        int count = recording.CountRuns(name, MatchBy);
        // The recorder has redacted the same text, so the step would look as if it never ran.
        if (hidden(name) || Check == ActivityRunCheck.RanBefore && !string.IsNullOrEmpty(other) && hidden(other))
            return (false, count, "The redaction rules of this run hide a name of this check in the recording. " +
                "Give the step a display name without personal data or secrets.");
        string found = $"'{name}' ran {Number(count)}";
        if (recording.Dropped > 0)
            return (false, count, $"{found}, but the recording lost {recording.Dropped} transitions. Put Super Initialize first, " +
                "or raise the limits of the flight recorder or the capture level.");
        if (!recording.IsComplete)
            return (false, count, $"{found}, but the recording may not have the whole run. Turn on the test profile, " +
                "put Super Initialize first and keep the names of all steps below 256 characters.");
        if (MatchBy == ActivityMatch.IdRef && recording.Runs.All(run => run.IdRef == null))
            return (false, count, "The recording has no designer IDs. Match by display name instead.");
        if (MatchBy == ActivityMatch.IdRef && count == 0)
        {
            // Studio builds an ID from the type, as in Sequence_1. Expressions never have one, so a missing ID alone means nothing.
            int end = name.LastIndexOf('_');
            string? type = end < 0 ? null : ActivityIdentity.ShortName(name[..end]);
            int unknown = recording.Runs.Count(run => run.IdRef == null && (type == null || type == ActivityIdentity.ShortName(run.ActivityType)));
            if (unknown > 0)
                return (false, count, $"The recording does not have '{name}', but {unknown} of its runs could be this step. " +
                    "They have no designer ID. Match by display name instead.");
        }
        switch (Check)
        {
            case ActivityRunCheck.RanTimes: return (count == times, count, $"{found}. Expected: {Number(times)}.");
            case ActivityRunCheck.NeverRan: return (count == 0, count, $"{found}. Expected: never.");
            case ActivityRunCheck.RanBefore:
                if (string.IsNullOrEmpty(other)) throw new ArgumentException("OtherActivity needs a name for this check.");
                bool before = recording.RanBefore(name, other, MatchBy);
                return (before, count, $"{found} and '{other}' ran {Number(recording.CountRuns(other, MatchBy))}. " +
                    $"'{name}' did {(before ? "" : "not ")}start first. Expected: before '{other}'.");
            default: throw new ArgumentOutOfRangeException(nameof(Check));
        }
    }

    private static string Number(int count) => count switch { 0 => "0 times", 1 => "once", _ => $"{count} times" };
}
