using System.Text;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

// Reads whole lines and remembers only the byte position. The file is closed while the workflow handles a batch,
// so an error, a stop or an abort cannot leave it open.
internal sealed class JsonLinesReader(string path)
{
    /// <summary>Largest line, and largest text of a batch, in bytes.</summary>
    internal const int MaxBytes = 16 * 1024 * 1024;

    internal static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _path = Path.GetFullPath(path);
    private long _offset;
    private long _line;

    /// <summary>Returns the next records, or an empty array at the end of the file.</summary>
    internal JToken[] Next(int batchSize)
    {
        using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
        Seek(file);
        var records = new List<JToken>();
        var buffer = new byte[64 * 1024];
        using var line = new MemoryStream();
        long bytes = 0;
        while (true)
        {
            var count = file.Read(buffer);
            var chunk = buffer.AsSpan(0, count);
            while (!chunk.IsEmpty)
            {
                var end = chunk.IndexOf((byte)'\n');
                line.Write(end < 0 ? chunk : chunk[..end]);
                // The line break does not count, also if it starts with a carriage return.
                if (line.Length > MaxBytes && (line.Length > MaxBytes + 1 || line.GetBuffer()[MaxBytes] != '\r'))
                    throw new InvalidDataException($"Line {_line + 1} is longer than {MaxBytes} bytes.");
                // Leave a line that does not fit for the next batch.
                if (records.Count > 0 && bytes + line.Length > MaxBytes) return records.ToArray();
                if (end < 0) break;
                Complete(line.Length + 1);
                if (records.Count == batchSize) return records.ToArray();
                chunk = chunk[(end + 1)..];
            }
            if (count > 0) continue;
            // The last line can lack a line break.
            if (line.Length > 0) Complete(line.Length);
            return records.ToArray();
        }

        void Complete(long consumed)
        {
            _line++;
            bytes += line.Length;
            if (Parse(line.GetBuffer().AsSpan(0, (int)line.Length)) is { } record) records.Add(record);
            _offset += consumed;
            line.SetLength(0);
        }
    }

    private void Seek(FileStream file)
    {
        if (_offset == 0)
        {
            Span<byte> mark = stackalloc byte[3];
            // JSON Lines has no byte order mark, but Windows tools often write one.
            if (file.Read(mark) == 3 && mark.SequenceEqual(Encoding.UTF8.Preamble)) _offset = 3;
        }
        else
        {
            file.Position = _offset - 1;
            var before = file.ReadByte();
            if (file.Length < _offset || (file.Length > _offset && _offset > 3 && before != '\n'))
                throw new IOException($"The file changed after line {_line} was read.");
        }
        file.Position = _offset;
    }

    // Blank lines are not records. They often end a file.
    private JToken? Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Trim(" \t\r"u8).IsEmpty) return null;
        try { return JsonInput.Parse(Utf8.GetString(bytes)); }
        catch (DecoderFallbackException) { throw new InvalidDataException($"Line {_line} is not valid UTF-8 text."); }
        catch (FormatException error) { throw new InvalidDataException($"Line {_line} {error.Message}"); }
    }
}
