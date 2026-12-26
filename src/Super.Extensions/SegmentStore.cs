using System.Text;

namespace Super.Extensions;

/// <summary>
/// Append-only files that wait on this disk for delivery. A segment holds whole lines of JSON. Its writer keeps
/// it open until it is delivered and deleted, so a file that nobody has open belongs to a process that ended.
/// The store never deletes a segment to make room. docs/audit-trail.md describes the files.
/// </summary>
internal sealed class SegmentStore
{
    private const int MaxFiles = 10000;
    // Far above what a writer puts in one segment. A larger file is not one of ours.
    private const long MaxSegment = 64 * 1024 * 1024;
    private readonly PrivateFiles _family;
    private readonly string _directory;
    private readonly long _maxBytes;

    internal SegmentStore(PrivateFiles family, string directory, long maxBytes)
    {
        PrivateFiles.Local(directory);
        (_family, _directory, _maxBytes) = (family, directory, maxBytes);
    }

    private FileInfo[] Files() => new DirectoryInfo(_directory) is { Exists: true } folder
        ? [.. folder.EnumerateFiles(_family.Pattern).Where(file => (file.Attributes & FileAttributes.ReparsePoint) == 0)] : [];

    /// <summary>Start an empty segment. A full store is an <see cref="IOException"/>.</summary>
    internal Segment Create()
    {
        var (stream, path) = _family.OpenAndKeep(_directory, DateTime.UtcNow);
        var segment = new Segment(stream, path);
        try
        {
            // Other processes use this folder too. Count after the file exists, so that whoever comes last sees all of them.
            var files = Files();
            if (files.Length <= MaxFiles && files.Sum(static file => file.Length) < _maxBytes) return segment;
            segment.Delete();
        }
        catch
        {
            segment.Dispose();
            throw;
        }
        throw new IOException("The local segment store is full.");
    }

    /// <summary>Take over the segments that no process has open, oldest first. The caller disposes each one.</summary>
    internal IEnumerable<Segment> Abandoned()
    {
        foreach (var file in Files().OrderBy(static file => file.Name, StringComparer.Ordinal))
        {
            Segment? segment = null;
            try
            {
                if (file.Length > MaxSegment) continue;
                // A second writer cannot open the file. On Unix that needs the exclusive form of the advisory lock.
                segment = new(new FileStream(file.FullName, FileMode.Open, FileAccess.ReadWrite,
                    OperatingSystem.IsWindows() ? FileShare.Read : FileShare.None, bufferSize: 0), file.FullName);
                if (segment.Length == 0)
                {
                    segment.Delete();
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                segment?.Dispose();
                continue;
            }
            yield return segment;
        }
    }
}

/// <summary>One open file of a <see cref="SegmentStore"/>. Not safe for concurrent use.</summary>
internal sealed class Segment : IDisposable
{
    private readonly FileStream _file;
    private readonly string _path;
    // Behind the last line. A line of JSON never starts with this sign.
    private string _marks = "";

    internal Segment(FileStream file, string path)
    {
        (_file, _path) = (file, path);
        // A process that died while writing leaves a part of its last line. Its start is rarely far from the end, and
        // a long outage can leave thousands of files that every run looks at.
        long start = Math.Max(0, file.Length - 4096);
        byte[] content = Read(start, file.Length);
        if (start > 0 && Array.IndexOf(content, (byte)'\n') < 0) (start, content) = (0, Read(0, file.Length));
        int end = Array.LastIndexOf(content, (byte)'\n') + 1;
        Length = start + end;
        if (end < content.Length && content[end] == '#') _marks = Encoding.ASCII.GetString(content, end, content.Length - end);
    }

    /// <summary>Bytes in complete lines.</summary>
    internal long Length { get; private set; }

    /// <summary>Add complete lines and wait until the disk has them. After an exception none of them count.</summary>
    internal void Append(ReadOnlySpan<byte> lines)
    {
        if (lines.Length == 0 || lines[^1] != '\n') throw new ArgumentException("Append complete lines.", nameof(lines));
        _marks = "";
        Write(lines);
        _file.Flush(flushToDisk: true);
        Length += lines.Length;
    }

    private void Write(ReadOnlySpan<byte> text)
    {
        _file.SetLength(Length);
        _file.Position = Length;
        _file.Write(text);
    }

    /// <summary>
    /// Remember a word about these lines for whoever takes the file over. It is no part of the content, and other lines remove it.
    /// This does not wait for the disk, so a machine that loses its power can forget the word.
    /// </summary>
    internal void Mark(string word)
    {
        _marks += "#" + word;
        Write(Encoding.ASCII.GetBytes(_marks));
    }

    internal bool HasMark(string word) => _marks.Split('#').Contains(word);

    internal byte[] Read() => Read(0, Length);

    private byte[] Read(long start, long end)
    {
        var bytes = new byte[end - start];
        _file.Position = start;
        for (int at = 0, count; at < bytes.Length; at += count)
            if ((count = _file.Read(bytes, at, bytes.Length - at)) == 0) throw new EndOfStreamException();
        return bytes;
    }

    /// <summary>Remove the file after its delivery.</summary>
    internal void Delete()
    {
        // Windows deletes only a closed file. Elsewhere keep the lock until the name is gone.
        if (OperatingSystem.IsWindows()) _file.Dispose();
        File.Delete(_path);
        _file.Dispose();
    }

    /// <summary>Close the file and leave it for a later process.</summary>
    public void Dispose() => _file.Dispose();
}
