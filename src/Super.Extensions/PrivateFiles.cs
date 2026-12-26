using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Super.Extensions;

// Keep prefixes closed over known formats. Retention may delete only files from the same family.
internal sealed class PrivateFiles
{
    internal static readonly PrivateFiles Flight = new("super-flight-", ".jsonl", "Flight recorder");
    internal static readonly PrivateFiles Failure = new("super-failure-", ".json", "Failure bundle");
    internal static readonly PrivateFiles Security = new("super-security-", ".jsonl", "Security event");
    internal static readonly PrivateFiles Audit = new("super-audit-", ".jsonl", "Audit trail");
    internal static readonly PrivateFiles Evidence = new("super-evidence-", ".bin", "Evidence");
    internal static readonly PrivateFiles AiUsage = new("super-ai-usage-", ".jsonl", "AI usage");
    internal static readonly PrivateFiles Policy = new("super-policy-", ".jws", "Policy cache");

    private readonly string _prefix, _suffix, _label;

    private PrivateFiles(string prefix, string suffix, string label) =>
        (_prefix, _suffix, _label) = (prefix, suffix, label);

    internal string Pattern => _prefix + "*" + _suffix;

    internal string Name(DateTime stamp, Guid id) =>
        _prefix + stamp.ToString(Timestamp, CultureInfo.InvariantCulture) + $"-{id:N}" + _suffix;

    internal const string Timestamp = "yyyyMMdd'T'HHmmssfffffff'Z'";
    private const int StampLength = 23;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly object Gate = new();

    internal string Publish(string directory, ReadOnlyMemory<byte> json, int maxFiles, int days, DateTime utcNow,
        Action<FileInfo>? delete = null)
    {
        _ = Utf8.GetCharCount(json.Span);
        return Add(directory, maxFiles, days, utcNow, delete ?? (file => file.Delete()), path =>
        {
            string? temporary = null;
            try
            {
                using (var stream = CreateTemporary(Path.GetDirectoryName(path)!, _prefix, out temporary))
                {
                    stream.Write(json.Span);
                    if (_suffix == ".jsonl") stream.WriteByte((byte)'\n');
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, path, overwrite: false);
                temporary = null;
                return path;
            }
            finally
            {
                if (temporary != null) File.Delete(temporary);
            }
        });
    }

    // Create an empty file for appending. Its writer has it open before the name exists,
    // so retention in another run or executor never finds it unused.
    internal (FileStream Stream, string Path) Open(string directory, int maxFiles, int days, DateTime utcNow) =>
        Add(directory, maxFiles, days, utcNow, DeleteUnlessOpen, OpenNew);

    // The same without retention, for files that must stay until they are delivered.
    internal (FileStream Stream, string Path) OpenAndKeep(string directory, DateTime utcNow)
    {
        var folder = Local(directory);
        Prepare(folder);
        return OpenNew(Path.Combine(folder.FullName, Name(utcNow, Guid.NewGuid())));
    }

    // Write a file of any size and return it open. Its name exists only once the content is complete, and it never replaces
    // another file. Until the caller closes it, nobody else can open it. Null if the name is taken.
    internal async Task<FileStream?> CreateAsync(string directory, string name, Func<Stream, Task> write)
    {
        var folder = Local(directory);
        Prepare(folder);
        string path = Path.Combine(folder.FullName, name);
        if (File.Exists(path)) return null;
        string? temporary = null;
        FileStream? stream = null;
        try
        {
            stream = CreateTemporary(folder.FullName, _prefix, out temporary);
            await write(stream).ConfigureAwait(false);
            stream.Flush(flushToDisk: true);
            if (!OperatingSystem.IsWindows())
            {
                // Only opening by name takes the lock that other processes check.
                stream.Dispose();
                stream = Claim(temporary);
            }
            try { MoveToNew(temporary, path); }
            catch (IOException) when (File.Exists(path)) { return null; }
            var created = stream;
            stream = null;
            return created;
        }
        finally
        {
            stream?.Dispose();
            if (temporary != null) File.Delete(temporary);
        }
    }

    // Open a file for reading so that nobody else can open it. Its owner can still delete it before closing it.
    internal static FileStream Claim(string path) =>
        new(path, FileMode.Open, FileAccess.Read, OperatingSystem.IsWindows() ? FileShare.Delete : FileShare.None);

    // Remove what a process left that ended during CreateAsync. With a number of days, also apply that retention. It counts
    // from the arrival of a file in this folder, because the name can be from a much earlier time.
    internal void Clean(string directory, int? days, DateTime utcNow)
    {
        var folder = Local(directory);
        if (!folder.Exists) return;
        lock (Gate)
        {
            if (days is { } age) Prune(folder, "", maxFiles: 10000, TimeSpan.FromDays(age), utcNow, DeleteUnlessOpen, byArrival: true);
            foreach (var file in folder.EnumerateFiles("." + _prefix + "*"))
                if (utcNow - file.LastWriteTimeUtc > TimeSpan.FromDays(1)) DeleteUnlessOpen(file);
        }
    }

    private (FileStream, string) OpenNew(string path)
    {
        if (OperatingSystem.IsWindows())
            return (new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, bufferSize: 0), path);
        CreateTemporary(Path.GetDirectoryName(path)!, _prefix, out string temporary).Dispose();
        FileStream? writer = null;
        try
        {
            // Opening by name also takes the advisory lock that DeleteUnlessOpen checks.
            writer = new FileStream(temporary, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, bufferSize: 0);
            File.Move(temporary, path, overwrite: false);
            return (writer, path);
        }
        catch
        {
            writer?.Dispose();
            File.Delete(temporary);
            throw;
        }
    }

    // Read the end of a file that several executors share, and append a line to it. Only one of them can have it
    // open, so two never build on the same total. An IOException means that it stayed busy. The stamp is the start of
    // the period that the file covers. The callback gets the lines, the last one first, and returns the new one, or
    // null to only read. An InvalidDataException means that the file has lost its content.
    internal void Update(string directory, DateTime stamp, Guid id, int days, TimeSpan patience, Func<IEnumerable<string>, string?> next)
    {
        var folder = Local(directory);
        Prepare(folder);
        string name = Name(stamp, id), path = Path.Combine(folder.FullName, name);
        long start = Environment.TickCount64;
        while (true)
        {
            try
            {
                if (!File.Exists(path) && CreateShared(folder, path))
                {
                    try { Prune(folder, name, maxFiles: 10000, TimeSpan.FromDays(days), stamp, DeleteUnlessOpen); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* The next new file tries again. */ }
                }
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new UnauthorizedAccessException();
                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, bufferSize: 0);
                Append(stream, next);
                return;
            }
            // Windows and .NET on Unix both report a file that somebody else has open as an IOException.
            catch (IOException ex) when (ex is not (DirectoryNotFoundException or PathTooLongException) &&
                Environment.TickCount64 - start < patience.TotalMilliseconds)
            {
                Thread.Sleep(5 + Random.Shared.Next(20));
            }
        }
    }

    private static void Append(FileStream stream, Func<IEnumerable<string>, string?> next)
    {
        // Even a new file has a line break.
        if (stream.Length == 0) throw new InvalidDataException("The shared file is empty.");
        if (next(LinesFromEnd(stream)) is not { } line) return;
        // A line that a crash cut off must not swallow this one.
        stream.Seek(-1, SeekOrigin.End);
        string text = stream.ReadByte() != '\n' ? "\n" + line + "\n" : line + "\n";
        long length = stream.Seek(0, SeekOrigin.End);
        try { stream.Write(Utf8.GetBytes(text)); }
        catch (IOException)
        {
            // Do not leave a part of the line, for example on a full disk.
            stream.SetLength(length);
            throw;
        }
    }

    // A line can be longer than the part that is read at once, so the part grows until it has a whole line.
    private static IEnumerable<string> LinesFromEnd(FileStream stream)
    {
        const int most = 1024 * 1024;
        long end = stream.Length;
        for (int part = 8192; end > 0;)
        {
            if (part > most || stream.Length - end > most) throw new InvalidDataException("The shared file has no readable end.");
            var bytes = new byte[Math.Min(end, part)];
            stream.Seek(end - bytes.Length, SeekOrigin.Begin);
            int count = 0;
            while (count < bytes.Length && stream.Read(bytes, count, bytes.Length - count) is > 0 and var read) count += read;
            // The last byte can be the end of the line that this looks for.
            int start = bytes.Length == end ? 0 : Array.IndexOf(bytes, (byte)'\n', 0, bytes.Length - 1) + 1;
            if (start == 0 && bytes.Length < end)
            {
                part *= 2;
                continue;
            }
            end -= bytes.Length - start;
            var lines = Encoding.UTF8.GetString(bytes, start, bytes.Length - start)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (int i = lines.Length - 1; i >= 0; i--) yield return lines[i];
        }
    }

    // File.Move checks for the target first on Unix and can then replace a file that somebody created in the meantime.
    // The caller deletes the temporary name.
    private static void MoveToNew(string temporary, string path)
    {
        if (OperatingSystem.IsWindows()) File.Move(temporary, path, overwrite: false);
        else if (Link(temporary, path) != 0) throw new IOException("Cannot publish a private file.");
    }

    // Two executors can create the file at the same time. The second one uses the file of the first.
    private bool CreateShared(DirectoryInfo folder, string path)
    {
        string? temporary = null;
        try
        {
            // A file without any content is therefore one that lost it.
            using (var stream = CreateTemporary(folder.FullName, _prefix, out temporary)) stream.WriteByte((byte)'\n');
            MoveToNew(temporary, path);
            return true;
        }
        catch (IOException) when (File.Exists(path)) { return false; }
        finally
        {
            if (temporary != null) File.Delete(temporary);
        }
    }

    private T Add<T>(string directory, int maxFiles, int days, DateTime utcNow, Action<FileInfo> delete, Func<string, T> create)
    {
        if (maxFiles is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(maxFiles));
        if (days is < 1 or > 3650) throw new ArgumentOutOfRangeException(nameof(days));
        if (utcNow.Kind != DateTimeKind.Utc) throw new ArgumentException("Supply a UTC timestamp.");
        var folder = Local(directory);

        // Serialize publication and retention across concurrent runs in this process.
        T created;
        bool pruned;
        lock (Gate)
        {
            Prepare(folder);
            string name = Name(utcNow, Guid.NewGuid());
            created = create(Path.Combine(folder.FullName, name));
            // Publication succeeded even if a reader holds an old report open.
            try { pruned = Prune(folder, name, maxFiles, TimeSpan.FromDays(days), utcNow, delete); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { pruned = false; }
        }
        if (!pruned) RunHealth.Warn("SUPER-D014", $"{_label} cleanup was incomplete. Check directory access and retention.");
        return created;
    }

    // Another run or executor can still be appending. Windows refuses to delete its file. Unix would
    // unlink it without an error, so take the file's lock and hold it until the name is gone.
    private static void DeleteUnlessOpen(FileInfo file)
    {
        try
        {
            using var claim = OperatingSystem.IsWindows() ? null : file.Open(FileMode.Open, FileAccess.Read, FileShare.None);
            file.Delete();
        }
        catch (IOException) { }
    }

    // Reject a relative, network or root path before touching the file system.
    internal static DirectoryInfo Local(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || directory.Contains('\0') ||
            !Path.IsPathFullyQualified(directory) || directory.StartsWith("//", StringComparison.Ordinal) ||
            directory.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("Supply an absolute local directory.");
        _ = Utf8.GetByteCount(directory);
        var folder = new DirectoryInfo(directory);
        if (folder.Parent == null || OperatingSystem.IsWindows() &&
            (folder.Root.FullName.Length != 3 || new DriveInfo(folder.Root.FullName).DriveType == DriveType.Network))
            throw new ArgumentException("Supply a local directory below the filesystem root.");
        return folder;
    }

    private static void Prepare(DirectoryInfo folder)
    {
        // Inspect each parent before creating its child. Leave existing permissions alone.
        var parents = new Stack<DirectoryInfo>();
        for (DirectoryInfo? part = folder; part != null; part = part.Parent)
        {
            if (parents.Count == 128) throw new IOException("The output path is too deep.");
            parents.Push(part);
        }
        foreach (var part in parents)
        {
            if (!part.Exists)
            {
                if (OperatingSystem.IsWindows()) Directory.CreateDirectory(part.FullName);
                else if (MakeDirectory(part.FullName, 0x1C0 /* 0700 */) != 0 && Marshal.GetLastPInvokeError() != 17 /* EEXIST */)
                    throw new IOException("Cannot create the output directory.");
                part.Refresh();
            }
            if (!part.Exists || (part.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Output paths must contain only ordinary directories.");
        }
    }

    private static FileStream CreateTemporary(string directory, string prefix, out string created)
    {
        // Set the cleanup path only after exclusive creation succeeds.
        if (OperatingSystem.IsWindows())
        {
            string path = Path.Combine(directory, $".{prefix}{Guid.NewGuid():N}.tmp");
            // CreateAsync renames the file while it is open and then reads it.
            var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Delete);
            created = path;
            return file;
        }
        // net6.0 has no UnixCreateMode. mkstemp creates an exclusive 0600 file.
        byte[] template = Utf8.GetBytes(Path.Combine(directory, $".{prefix}XXXXXX") + "\0");
        int descriptor = MakeTemporary(template);
        if (descriptor < 0) throw new IOException("Cannot create a private file.");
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

    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link([MarshalAs(UnmanagedType.LPUTF8Str)] string existing, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [DllImport("libc", EntryPoint = "mkstemp")]
    private static extern int MakeTemporary([In, Out] byte[] template);

    private bool Prune(DirectoryInfo folder, string current, int maxFiles, TimeSpan age, DateTime now,
        Action<FileInfo> delete, bool byArrival = false)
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
        foreach (var (file, named) in List(folder))
        {
            if (file.Name == current) continue;
            var stamp = byArrival ? file.LastWriteTimeUtc : named;
            if (now - stamp > age) Remove(file);
            else
            {
                keep.Enqueue(file, stamp);
                if (keep.Count >= maxFiles) Remove(keep.Dequeue());
            }
        }
        return ok;
    }

    /// <summary>The ordinary files of this family with the time in their names, in no particular order.</summary>
    internal IEnumerable<(FileInfo File, DateTime Stamp)> List(DirectoryInfo folder)
    {
        int start = _prefix.Length;
        foreach (var file in folder.EnumerateFiles(_prefix + "*" + _suffix))
        {
            var name = file.Name;
            if (name.Length == start + StampLength + 1 + 32 + _suffix.Length &&
                DateTime.TryParseExact(name.AsSpan(start, StampLength), Timestamp,
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var stamp) &&
                Guid.TryParseExact(name.AsSpan(start + StampLength + 1, 32), "N", out var id) &&
                id != Guid.Empty && Name(stamp, id) == name && (file.Attributes & FileAttributes.ReparsePoint) == 0)
                yield return (file, stamp);
        }
    }
}
