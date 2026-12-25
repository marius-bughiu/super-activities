using System.Globalization;
using System.Text;

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// A stable identity for the metrics of one run at a time. Runs that follow each other share it, so a backend keeps as
/// many sets of series as runs were active at once, and not one for each job. Two runs at the same time never have the
/// same one. The operating system releases the lock of the file when a process ends in any way.
/// See docs/metrics-identity.md.
/// </summary>
internal sealed class MetricSlot
{
    internal const int Count = 64;
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    // Prometheus refuses values from further ahead.
    private static readonly TimeSpan MaxStep = TimeSpan.FromMinutes(10);
    /// <summary>Another folder for tests.</summary>
    internal static string? Folder { get; set; }
    private readonly FileStream? _lock;

    /// <summary>Position among the slots of this user, or null without a lock.</summary>
    internal int? Index { get; }
    /// <summary>The same for every run that gets this slot.</summary>
    internal string Id { get; }
    /// <summary>
    /// What to add to a configured ID. Every user has slots of their own, so the number alone would exist twice on one
    /// computer. The folder tells the users apart. Unlike the ID it is the same in every new container of one image.
    /// </summary>
    internal string Suffix { get; }

    /// <summary>
    /// The first time that no earlier run with this identity used. Prometheus keeps milliseconds and refuses values that
    /// are not newer than the last one. Short jobs can follow each other within one, and the clock can go back.
    /// </summary>
    internal DateTime Start { get; }

    private MetricSlot(FileStream? file, int? index, string id, DateTime last)
    {
        (_lock, Index, Id) = (file, index, id);
        Suffix = file == null ? id[..8] : FormattableString.Invariant($"{Checksum(Path.GetDirectoryName(file.Name)!):x8}-{index}");
        // A clock that was far ahead and is right again must not move new values into the future.
        var now = DateTime.UtcNow;
        Start = Truncate(last > now && last < now + MaxStep ? last : now).AddMilliseconds(1);
    }

    /// <summary>Take the first free slot. If there is none, the run gets a random ID, because wrong numbers are worse than more series.</summary>
    internal static MetricSlot Acquire()
    {
        try
        {
            var folder = Folder ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify) switch { "" => null, var local => Path.Combine(local, "SuperActivities", "MetricSlots") };
            if (folder != null)
            {
                Directory.CreateDirectory(folder);
                for (int i = 0; i < Count; i++)
                    if (TryOpen(Path.Combine(folder, i.ToString("00", CultureInfo.InvariantCulture))) is { } file) return Read(file, i);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException) { }
        return new(null, null, NewId(), default);
    }

    private static FileStream? TryOpen(string path)
    {
        // Other processes wait for nothing here. They take the next slot.
        try { return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 0); }
        catch (IOException) { return null; }
    }

    // The ID is random, because the name of the computer alone can exist twice. The last time follows it. Text that
    // nobody here wrote is replaced.
    private static MetricSlot Read(FileStream file, int index)
    {
        var buffer = new byte[64];
        int length = 0;
        for (int read; length < buffer.Length && (read = file.Read(buffer, length, buffer.Length - length)) > 0;) length += read;
        var parts = Encoding.ASCII.GetString(buffer, 0, length).Split(' ');
        if (parts.Length == 2 && Guid.TryParseExact(parts[0], "N", out var known) &&
            DateTime.TryParseExact(parts[1], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var last))
            return new(file, index, known.ToString("N"), last);
        var slot = new MetricSlot(file, index, NewId(), default);
        slot.Write(slot.Start);
        return slot;
    }

    private void Write(DateTime last)
    {
        _lock!.Position = 0;
        _lock.Write(Encoding.ASCII.GetBytes($"{Id} {last.ToString(TimeFormat, CultureInfo.InvariantCulture)}"));
        _lock.SetLength(_lock.Position);
    }

    private static DateTime Truncate(DateTime time) => new(time.Ticks - time.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);

    // FNV-1a. It only has to differ between the users of one computer, and to be the same in every process.
    private static uint Checksum(string text)
    {
        uint hash = 2166136261;
        foreach (byte value in Encoding.UTF8.GetBytes(text)) hash = unchecked((hash ^ value) * 16777619);
        return hash;
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>Give the slot to the next run.</summary>
    /// <param name="last">The time of the last value.</param>
    internal void Release(DateTime last)
    {
        if (_lock == null) return;
        try { Write(last); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _lock.Dispose();
    }
}
