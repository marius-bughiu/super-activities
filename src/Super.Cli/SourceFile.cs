using System.Text;

namespace Super.Cli;

internal sealed class SourceFile
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    internal const int MaxBytes = 32 * 1024 * 1024;
    private readonly Encoding _encoding;

    private SourceFile(string path, Encoding encoding, byte[] input)
    {
        Path = path;
        _encoding = encoding;
        Text = encoding.GetString(input.AsSpan(encoding.Preamble.Length));
        if (Text.Contains('\0')) throw new InvalidDataException("Use UTF-8 or UTF-16 text with a byte order mark.");
    }

    internal string Path { get; }
    internal string Text { get; }

    internal static SourceFile Read(string path)
    {
        RequireOrdinaryPath(path);
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes)
            throw new InvalidDataException("The file is larger than 32 MiB. Review it in Studio.");
        byte[] raw = new byte[stream.Length];
        stream.ReadExactly(raw);
        return Decode(path, raw);
    }

    /// <summary>Text that comes from another place than the file system, such as a commit.</summary>
    internal static SourceFile Decode(string path, byte[] raw)
    {
        var bytes = raw.AsSpan();
        Encoding encoding = bytes.StartsWith(Encoding.UTF8.Preamble) ? new UTF8Encoding(true, true) :
            bytes.StartsWith(Encoding.Unicode.Preamble) ? new UnicodeEncoding(false, true, true) :
            bytes.StartsWith(Encoding.BigEndianUnicode.Preamble) ? new UnicodeEncoding(true, true, true) : Utf8;
        return new SourceFile(path, encoding, raw);
    }

    /// <summary>
    /// Whether a file or folder is a symbolic link or a junction. A file that OneDrive keeps in the cloud is a reparse point too,
    /// but it leads nowhere else.
    /// </summary>
    internal static bool IsLink(FileSystemInfo item) => (item.Attributes & FileAttributes.ReparsePoint) != 0 && item.LinkTarget != null;

    // Reject links inside the selected project, including directory junctions.
    internal static void RequireOrdinaryPath(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Symbolic links and junctions are not editable project paths.");
    }

    internal bool SameEncoding(SourceFile other) => _encoding.Equals(other._encoding);

    internal void Replace(string expected, string replacement)
    {
        string temporary = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(Path));
                using var writer = new StreamWriter(stream, _encoding);
                writer.Write(replacement);
            }
            // Check immediately before renaming, including edits made while writing the temporary file.
            var current = Read(Path);
            if (current.Text != expected || !SameEncoding(current))
                throw new InvalidDataException($"The file changed during planning. Review {Path} before retrying.");
            File.Move(temporary, Path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}

internal sealed record Change(SourceFile Source, string Updated)
{
    internal static void Apply(IEnumerable<Change> changes)
    {
        var applied = new Stack<Change>();
        try
        {
            foreach (var change in changes)
            {
                change.Source.Replace(change.Source.Text, change.Updated);
                applied.Push(change);
            }
        }
        catch (Exception failure)
        {
            // A concurrent edit can prevent one restore. Keep it intact and
            // continue with the other files, including the project manifest.
            var conflicts = new List<string>();
            foreach (var change in applied)
            {
                try { change.Source.Replace(change.Updated, change.Source.Text); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                    InvalidDataException or ArgumentException or NotSupportedException)
                {
                    conflicts.Add(change.Source.Path);
                }
            }
            if (conflicts.Count > 0)
                throw new InvalidDataException("Edit failed and rollback was incomplete. Inspect these files before retrying." +
                    Environment.NewLine + string.Join(Environment.NewLine, conflicts), failure);
            throw;
        }
    }

    internal void PrintDiff(TextWriter output, string root)
    {
        string path = Path.GetRelativePath(root, Source.Path).Replace('\\', '/');
        output.WriteLine($"--- a/{path}");
        output.WriteLine($"+++ b/{path}");
        // Match XML line boundaries, including a lone carriage return. Never
        // pass the source's carriage returns to the preview terminal.
        string[] Lines(string text)
        {
            var lines = text.Split(["\r\n", "\r", "\n"], StringSplitOptions.None);
            // A final separator ends the preceding line. Otherwise the marker
            // belongs to the last line and travels with it when it changes.
            if (lines[^1].Length == 0) Array.Resize(ref lines, lines.Length - 1);
            else lines[^1] += output.NewLine + @"\ No newline at end of file";
            return lines;
        }
        var before = Lines(Source.Text);
        var after = Lines(Updated);
        // A moved reference can remove lines. An empty unified diff range
        // names the preceding line, including line zero at the start.
        static string Range(int start, int end) => $"{(start == end ? start : start + 1)},{end - start}";
        int a = 0, b = 0;
        while (a < before.Length || b < after.Length)
        {
            if (a < before.Length && b < after.Length && before[a] == after[b])
            {
                a++;
                b++;
                continue;
            }

            int startA = a, startB = b;
            int match = a < before.Length ? Array.IndexOf(after, before[a], b) : -1;
            if (match >= 0) b = match;
            else
            {
                if (a < before.Length) a++;
                match = a < before.Length ? Array.IndexOf(after, before[a], b) : -1;
                b = match < 0 ? Math.Min(b + 1, after.Length) : match;
                if (a == before.Length) b = after.Length;
            }
            output.WriteLine($"@@ -{Range(startA, a)} +{Range(startB, b)} @@");
            for (int i = startA; i < a; i++) output.WriteLine("-" + before[i]);
            for (int i = startB; i < b; i++) output.WriteLine("+" + after[i]);
        }
    }
}
