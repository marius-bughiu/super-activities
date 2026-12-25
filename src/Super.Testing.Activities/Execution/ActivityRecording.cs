using System.Activities.Tracking;
using System.Text.Json;
using Super.Extensions;

namespace Super.Testing.Activities;

/// <summary>How a check finds an activity in a recording.</summary>
public enum ActivityMatch
{
    /// <summary>The display name, with the same case.</summary>
    DisplayName,
    /// <summary>The designer ID, such as Sequence_1. The host does not always keep it.</summary>
    IdRef
}

/// <summary>One execution of an activity. Loops and retries have one entry for each.</summary>
public sealed class ActivityRun
{
    internal ActivityRun() { }

    /// <summary>Name in the recording, after the redaction of the run.</summary>
    public string DisplayName { get; internal init; } = "";

    /// <summary>Designer ID, or null if the host did not keep it.</summary>
    public string? IdRef { get; internal init; }

    /// <summary>Full name of the activity type.</summary>
    public string ActivityType { get; internal init; } = "";

    /// <summary>ID of this execution within the workflow run.</summary>
    public string InstanceId { get; internal init; } = "";

    /// <summary>Last recorded state, such as Closed or Faulted.</summary>
    public string State { get; internal set; } = "";

    /// <summary>Time of the first recorded state.</summary>
    public DateTime FirstSeen { get; internal init; }

    /// <summary>Measured time, or null if the activity did not end.</summary>
    public TimeSpan? Duration { get; internal set; }
}

/// <summary>Reads the JSON of Get Flight Recorder or of a recorder test profile and answers questions about the run.</summary>
public sealed class ActivityRecording
{
    private const string Kind = TelemetrySchema.Prefix + "diagnostics.flight";
    // The recorder cuts longer names, so a longer one could never match.
    private const int MaxName = 256, MaxIdRef = 128;

    private ActivityRecording(List<ActivityRun> runs, long dropped, bool complete) =>
        (Runs, Dropped, IsComplete) = (runs.AsReadOnly(), dropped, complete && dropped == 0);

    /// <summary>Every execution in the order in which the activities started.</summary>
    public IReadOnlyList<ActivityRun> Runs { get; }

    /// <summary>Transitions that the recording lost to its limits. With the test profile also those that a capture level hid or that came too early.</summary>
    public long Dropped { get; }

    /// <summary>
    /// Whether the recording has every step from the start of the workflow until it was read, with its full name. Only a recorder with the
    /// test profile can confirm that. Do not trust a count or an order otherwise.
    /// </summary>
    public bool IsComplete { get; }

    /// <summary>Reads a recording.</summary>
    /// <exception cref="ArgumentException">The text is not a flight recording of version 1.</exception>
    public static ActivityRecording Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.GetProperty("type"u8).GetString() != Kind ||
                root.GetProperty("schemaVersion"u8).GetString()?.StartsWith("1.", StringComparison.Ordinal) != true)
                throw new FormatException();
            var runs = new List<ActivityRun>();
            var known = new Dictionary<string, ActivityRun>(StringComparer.Ordinal);
            foreach (var step in root.GetProperty("transitions"u8).EnumerateArray())
            {
                string state = step.GetProperty("state"u8).GetString()!;
                string id = step.GetProperty("instanceId"u8).GetString()!;
                TimeSpan? duration = step.GetProperty("durationMs"u8) is { ValueKind: JsonValueKind.Number } time
                    ? TimeSpan.FromMilliseconds(time.GetDouble()) : null;
                if (known.TryGetValue(id, out var run))
                {
                    (run.State, run.Duration) = (state, duration ?? run.Duration);
                    continue;
                }
                // The engine cancels a scheduled activity that never started with this state alone.
                if (state == ActivityStates.Canceled) continue;
                runs.Add(known[id] = new()
                {
                    DisplayName = step.GetProperty("displayName"u8).GetString()!,
                    IdRef = step.GetProperty("idRef"u8).GetString(),
                    ActivityType = step.GetProperty("activityType"u8).GetString()!,
                    InstanceId = id,
                    State = state,
                    FirstSeen = step.GetProperty("eventTime"u8).GetDateTime(),
                    Duration = duration
                });
            }
            return new(runs, root.GetProperty("dropped"u8).GetInt64(),
                root.TryGetProperty("complete"u8, out var complete) && complete.GetBoolean());
        }
        // A parser message can quote a display name.
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new ArgumentException("The recording is not the JSON of Get Flight Recorder.", nameof(json));
        }
    }

    /// <summary>
    /// How often an activity ran. Check <see cref="IsComplete"/> before you use the number. A name that the redaction of
    /// the run changed is never found.
    /// </summary>
    public int CountRuns(string activity, ActivityMatch by = ActivityMatch.DisplayName) => Positions(activity, by).Count();

    /// <summary>Whether both activities ran and the first run of one started before the first run of the other.</summary>
    public bool RanBefore(string activity, string other, ActivityMatch by = ActivityMatch.DisplayName) =>
        Positions(activity, by).Append(int.MaxValue).First() is var first && Positions(other, by).Append(-1).First() is var second &&
        first < second;

    private IEnumerable<int> Positions(string activity, ActivityMatch by)
    {
        if (!Enum.IsDefined(by)) throw new ArgumentOutOfRangeException(nameof(by));
        int limit = by == ActivityMatch.IdRef ? MaxIdRef : MaxName;
        if (string.IsNullOrEmpty(activity) || activity.Length > limit)
            throw new ArgumentException($"Name an activity with 1 to {limit} characters.", nameof(activity));
        return Enumerable.Range(0, Runs.Count)
            .Where(i => (by == ActivityMatch.IdRef ? Runs[i].IdRef : Runs[i].DisplayName) == activity);
    }
}
