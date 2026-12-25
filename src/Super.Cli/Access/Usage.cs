namespace Super.Cli.Access;

/// <summary>The time that a report covers. The end is not part of it.</summary>
internal sealed record Window(DateTime End, int Days)
{
    internal DateTime Start => End.AddDays(-Days);

    /// <summary>Full days since the start. A day begins at the same time as the window.</summary>
    internal int Day(DateTime time) => (int)((time - Start).Ticks / TimeSpan.TicksPerDay);
}

/// <summary>
/// One line of the integration map. Without a target, Kind is the event that named none. FromStep is false if the folder is
/// the one of the job. The step can then have used another folder without a record of it.
/// </summary>
internal readonly record struct UsageKey(string? Process, string? Account, string? Folder, string Kind, string? Target, bool FromStep = false);

internal sealed class Usage
{
    internal long Count { get; private set; }
    internal DateTime First { get; private set; } = DateTime.MaxValue;
    internal DateTime Last { get; private set; } = DateTime.MinValue;

    internal void Add(DateTime time) => Add(1, time, time);

    internal void Add(Usage other) => Add(other.Count, other.First, other.Last);

    private void Add(long count, DateTime first, DateTime last)
    {
        Count += count;
        if (first < First) First = first;
        if (last > Last) Last = last;
    }
}

internal sealed class ProcessUsage
{
    internal Usage Events { get; } = new();
    internal HashSet<int> Days { get; } = [];
    /// <summary>Whether an event shows an action and not only that a job ran.</summary>
    internal bool HasActions { get; set; }
}

/// <summary>
/// Adds up events without keeping them. The memory depends on the number of distinct lines in the integration map
/// and not on the number of events.
/// </summary>
internal sealed class UsageLog(Window window, Func<string?, string?, string?> account, int limit = UsageLog.MaxTargets)
{
    internal const int MaxTargets = 100_000;

    private readonly SafeText _text = new();

    internal Window Window => window;
    internal Dictionary<UsageKey, Usage> Targets { get; } = [];
    // A process without a name has the empty text as its key.
    internal Dictionary<string, ProcessUsage> Processes { get; } = new(StringComparer.Ordinal);
    /// <summary>Accounts with an event of an action. Runs alone do not say what an account used.</summary>
    internal HashSet<string> ActiveAccounts { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Usage Events { get; } = new();
    internal long OutsideWindow { get; private set; }
    /// <summary>Events that say nothing about the work of a robot, such as a delivery test or a command of a coding agent.</summary>
    internal long Ignored { get; private set; }
    internal long Withheld { get; private set; }

    internal void Add(DateTime time, EventRecord record)
    {
        string kind = record.Event!;
        if (EventRecord.IsIgnored(kind))
        {
            Ignored++;
            return;
        }
        if (time < window.Start || time >= window.End)
        {
            OutsideWindow++;
            return;
        }

        string? process = Clean(record.Process);
        string? who = Clean(account(record.Robot, record.User));
        // A step can read an asset of another folder than the one the job runs in.
        string? home = Folder(record.FolderLabel);
        string? path = record.Values.Find(value => value.Name is "FolderPath" or "OrchestratorFolderPath").Value;
        bool fromStep = !string.IsNullOrWhiteSpace(path);
        string? folder = fromStep ? Folder(path) : home;
        Events.Add(time);
        if (!Processes.TryGetValue(process ?? "", out var usage)) Processes.Add(process ?? "", usage = new());
        usage.Events.Add(time);
        usage.Days.Add(window.Day(time));
        if (EventRecord.IsAction(kind))
        {
            usage.HasActions = true;
            if (who != null) ActiveAccounts.Add(who);
        }

        // Says that the account worked in this folder, or that the folder is unknown.
        Count(new(process, who, folder, "folder", folder, fromStep), time);
        if (home != null && home != folder) Count(new(process, who, home, "folder", home), time);
        foreach (var (type, name) in TargetReader.Read(record))
            Count(new(process, who, HasFolder(type) ? folder : null, type, Clean(name), fromStep && HasFolder(type)), time);
    }

    /// <summary>Whether two folders can hold different things with the same name.</summary>
    internal static bool HasFolder(string kind) => kind is "asset" or "credential" or "secret" or "queue" or "bucket" or "folder"
        or "asset.read" or "credential.read" or "secret.read";

    private void Count(UsageKey key, DateTime time)
    {
        if (!Targets.TryGetValue(key, out var usage))
        {
            // Leaving out the rest could make an access look unused.
            if (Targets.Count >= limit)
                throw new InvalidDataException(FormattableString.Invariant(
                    $"The events name more than {limit} different combinations of process, account, folder and target. Report on fewer processes at once."));
            Targets.Add(key, usage = new());
        }
        usage.Add(time);
    }

    // A folder that Super hid can be any folder.
    private string? Folder(string? text) => text != null && SafeText.IsHidden(text) ? null : Clean(text);

    private string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string clean = _text.Clean(text.Trim());
        if (clean == SafeText.Withheld) Withheld++;
        return clean;
    }
}
