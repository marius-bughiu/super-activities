namespace Super.Cli.Access;

/// <summary>The time that a report covers. The end is not part of it.</summary>
internal sealed record Window(DateTime End, int Days)
{
    internal DateTime Start => End.AddDays(-Days);

    /// <summary>Full days since the start. A day begins at the same time as the window.</summary>
    internal int Day(DateTime time) => (int)((time - Start).Ticks / TimeSpan.TicksPerDay);
}

/// <summary>
/// One kind of evidence. The names are the full ones from the export and can hold a secret, so <see cref="SafeText"/> has to
/// clean them before anybody reads them. FromStep is false if the folder is the one of the job. The step can then have used
/// another folder without a record of it. AnyKind is the one of <see cref="Access.Target"/>.
/// For the kind folder, Folder is the one of the job and Target the one of the step. Both together are one event.
/// </summary>
internal readonly record struct UsageKey(string? Process, string? Account, string? Folder, string Kind, string? Target, bool FromStep = false, bool AnyKind = false);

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
    /// <summary>How many events of each kind did not say everything that they reached.</summary>
    internal SortedDictionary<string, long> WithoutTarget { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Adds up events without keeping them. The memory depends on the number of distinct lines in the integration map
/// and not on the number of events.
/// </summary>
internal sealed class UsageLog(Window window, Func<string?, string?, string?> account, int limit = UsageLog.MaxTargets)
{
    internal const int MaxTargets = 100_000;

    internal SafeText Text { get; } = new();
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

        string? process = Name(record.Process);
        string? who = Name(account(record.Robot, record.User));
        // A step can read an asset of another folder than the one the job runs in.
        string? home = Folder(record.FolderLabel);
        string? path = record.Values.Find(value => value.Name is "FolderPath" or "OrchestratorFolderPath").Value;
        bool fromStep = !string.IsNullOrWhiteSpace(path);
        string? step = Folder(path);
        Events.Add(time);
        if (!Processes.TryGetValue(process ?? "", out var usage)) Processes.Add(process ?? "", usage = new());
        usage.Events.Add(time);
        usage.Days.Add(window.Day(time));
        if (EventRecord.IsAction(kind))
        {
            usage.HasActions = true;
            if (who != null) ActiveAccounts.Add(who);
        }

        // Says where the account worked, or that nobody can tell.
        Count(new(process, who, home, "folder", step, fromStep), time);
        // A folder that is not recorded shows as missing. One that is hidden is a target that nobody can see.
        bool open = IsUnknown(record.FolderLabel) || IsUnknown(path);
        foreach (var (type, name, anyKind) in TargetReader.Read(record))
        {
            bool placed = HasFolder(type);
            Count(new(process, who, !placed ? null : fromStep ? step : home, type, Name(name), fromStep && placed, anyKind), time);
            open |= name == null || IsUnknown(name);
        }
        if (open) usage.WithoutTarget[kind] = usage.WithoutTarget.GetValueOrDefault(kind) + 1;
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

    private bool IsUnknown(string? text) => text != null && (SafeText.IsHidden(text) || Text.IsSecret(text.Trim()));

    // A folder that Super hid can be any folder.
    private string? Folder(string? text) => text != null && SafeText.IsHidden(text) ? null : Name(text);

    // The full name, because two names can look the same after they are cleaned.
    private string? Name(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string name = text.Trim();
        if (Text.IsSecret(name)) Withheld++;
        return name;
    }
}
