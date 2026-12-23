using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Super.Extensions;

namespace Super.Diagnostics.Activities;

internal static class FlightFiles
{
    private sealed record Format(string Prefix, string Suffix, string Label)
    {
        internal string Name(DateTime stamp, Guid id) =>
            Prefix + stamp.ToString(Timestamp, CultureInfo.InvariantCulture) + $"-{id:N}" + Suffix;
    }

    private static readonly Format Flight = new("super-flight-", ".jsonl", "Flight recorder");
    private static readonly Format Failure = new("super-failure-", ".json", "Failure bundle");
    private const string Timestamp = "yyyyMMdd'T'HHmmssfffffff'Z'";
    private const int StampLength = 23;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly object Gate = new();

    // The recorder supplies one compact JSON value. Never reserialize its private fields.
    internal static string Write(string directory, ReadOnlyMemory<byte> json, int maxFiles, int days, DateTime utcNow,
        Action<FileInfo>? delete = null)
    {
        if (json.Length is 0 or > 8 * 1024 * 1024 || json.Span.IndexOfAny((byte)'\r', (byte)'\n') >= 0)
            throw new ArgumentException("Supply one compact snapshot within the size limit.");
        return Publish(Flight, directory, json, maxFiles, days, utcNow, delete);
    }

    internal static string WriteFailure(string directory, ReadOnlyMemory<byte> json, int maxFiles, int days, DateTime utcNow)
    {
        if (json.Length is 0 or > 16 * 1024 * 1024)
            throw new ArgumentException("Supply a failure bundle within the size limit.");
        try
        {
            // Validate one complete document without allocating a second copy of the recording.
            var reader = new Utf8JsonReader(json.Span);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new JsonException();
            reader.Skip();
            if (reader.Read()) throw new JsonException();
        }
        catch (JsonException) { throw new ArgumentException("Supply one JSON failure bundle."); }
        return Publish(Failure, directory, json, maxFiles, days, utcNow, null);
    }

    private static string Publish(Format format, string directory, ReadOnlyMemory<byte> json, int maxFiles,
        int days, DateTime utcNow, Action<FileInfo>? delete)
    {
        if (maxFiles is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(maxFiles));
        if (days is < 1 or > 3650) throw new ArgumentOutOfRangeException(nameof(days));
        if (utcNow.Kind != DateTimeKind.Utc) throw new ArgumentException("Supply a UTC timestamp.");
        _ = Utf8.GetCharCount(json.Span);
        if (string.IsNullOrWhiteSpace(directory) || directory.Contains('\0') ||
            !Path.IsPathFullyQualified(directory) || directory.StartsWith("//", StringComparison.Ordinal) ||
            directory.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("Supply an absolute local directory.");
        _ = Utf8.GetByteCount(directory);
        var folder = new DirectoryInfo(directory);
        if (folder.Parent == null || OperatingSystem.IsWindows() &&
            (folder.Root.FullName.Length != 3 || new DriveInfo(folder.Root.FullName).DriveType == DriveType.Network))
            throw new ArgumentException("Supply a local directory below the filesystem root.");

        // Serialize publication and retention across concurrent runs in this process.
        string path;
        bool pruned;
        lock (Gate)
        {
            Prepare(folder);
            string name = format.Name(utcNow, Guid.NewGuid());
            path = Path.Combine(folder.FullName, name);
            string? temporary = null;
            try
            {
                using (var stream = CreateTemporary(folder.FullName, format.Prefix, out temporary))
                {
                    stream.Write(json.Span);
                    if (format == Flight) stream.WriteByte((byte)'\n');
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, path, overwrite: false);
                temporary = null;
            }
            finally
            {
                if (temporary != null) File.Delete(temporary);
            }
            // Publication succeeded even if a reader holds an old report open.
            try { pruned = Prune(format, folder, name, maxFiles, TimeSpan.FromDays(days), utcNow, delete ?? (file => file.Delete())); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { pruned = false; }
        }
        if (!pruned) RunHealth.Warn("SUPER-D014", $"{format.Label} cleanup was incomplete. Check directory access and retention.");
        return path;
    }

    private static void Prepare(DirectoryInfo folder)
    {
        // Inspect each parent before creating its child. Leave existing permissions alone.
        var parents = new Stack<DirectoryInfo>();
        for (DirectoryInfo? part = folder; part != null; part = part.Parent)
        {
            if (parents.Count == 128) throw new IOException("The snapshot path is too deep.");
            parents.Push(part);
        }
        foreach (var part in parents)
        {
            if (!part.Exists)
            {
                if (OperatingSystem.IsWindows()) Directory.CreateDirectory(part.FullName);
                else if (MakeDirectory(part.FullName, 0x1C0 /* 0700 */) != 0 && Marshal.GetLastPInvokeError() != 17 /* EEXIST */)
                    throw new IOException("Cannot create the snapshot directory.");
                part.Refresh();
            }
            if (!part.Exists || (part.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Snapshot paths must contain only ordinary directories.");
        }
    }

    private static FileStream CreateTemporary(string directory, string prefix, out string created)
    {
        // Set the cleanup path only after exclusive creation succeeds.
        if (OperatingSystem.IsWindows())
        {
            string path = Path.Combine(directory, $".{prefix}{Guid.NewGuid():N}.tmp");
            var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = path;
            return file;
        }
        // net6.0 has no UnixCreateMode. mkstemp creates an exclusive 0600 file.
        byte[] template = Utf8.GetBytes(Path.Combine(directory, $".{prefix}XXXXXX") + "\0");
        int descriptor = MakeTemporary(template);
        if (descriptor < 0) throw new IOException("Cannot create a private snapshot.");
        var handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        try
        {
            created = Utf8.GetString(template, 0, template.Length - 1);
            return new FileStream(handle, FileAccess.Write);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    [DllImport("libc", EntryPoint = "mkdir", SetLastError = true)]
    private static extern int MakeDirectory([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    [DllImport("libc", EntryPoint = "mkstemp")]
    private static extern int MakeTemporary([In, Out] byte[] template);

    private static bool Prune(Format format, DirectoryInfo folder, string current, int maxFiles, TimeSpan age, DateTime now,
        Action<FileInfo> delete)
    {
        bool ok = true;
        void Remove(FileInfo file)
        {
            try { delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ok = false; }
        }
        // Reserve a slot for this write even when clocks tie or move backwards.
        // The heap holds at most maxFiles entries regardless of the directory size.
        var keep = new PriorityQueue<FileInfo, DateTime>();
        int start = format.Prefix.Length;
        foreach (var file in folder.EnumerateFiles(format.Prefix + "*" + format.Suffix))
        {
            var name = file.Name;
            if (name == current || name.Length != start + StampLength + 1 + 32 + format.Suffix.Length ||
                !DateTime.TryParseExact(name.AsSpan(start, StampLength), Timestamp,
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var stamp) ||
                !Guid.TryParseExact(name.AsSpan(start + StampLength + 1, 32), "N", out var id) ||
                id == Guid.Empty || format.Name(stamp, id) != name || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                continue;
            if (now - stamp > age) Remove(file);
            else
            {
                keep.Enqueue(file, stamp);
                if (keep.Count >= maxFiles) Remove(keep.Dequeue());
            }
        }
        return ok;
    }
}
