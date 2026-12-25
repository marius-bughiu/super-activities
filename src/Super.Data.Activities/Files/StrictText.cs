using System.Text;

namespace Super.Data.Activities;

/// <summary>
/// Reads a text file so that a wrong byte is an error. A StreamReader changes to an encoding that replaces wrong bytes
/// when it finds a byte order mark, and in .NET 6 it drops half of a character at the end of the file.
/// </summary>
internal sealed class StrictText : TextReader
{
    // UTF-32 comes first, because its little-endian mark starts like the one of UTF-16.
    private static readonly (byte[] Mark, Encoding Encoding)[] Marks =
    [
        ([0xEF, 0xBB, 0xBF], Cell.Utf8),
        ([0xFF, 0xFE, 0, 0], new UTF32Encoding(false, false, throwOnInvalidCharacters: true)),
        ([0, 0, 0xFE, 0xFF], new UTF32Encoding(true, false, throwOnInvalidCharacters: true)),
        ([0xFF, 0xFE], new UnicodeEncoding(false, false, throwOnInvalidBytes: true)),
        ([0xFE, 0xFF], new UnicodeEncoding(true, false, throwOnInvalidBytes: true))
    ];

    private readonly Stream _file;
    private readonly Decoder _decoder;
    private readonly byte[] _bytes = new byte[64 * 1024];
    private int _start, _end;
    private bool _ended;

    /// <summary>Uses the encoding of the byte order mark, or the given one with its exception fallback. Owns the file.</summary>
    internal StrictText(Stream file, Encoding encoding)
    {
        _file = file;
        for (int count; _end < 4 && (count = file.Read(_bytes, _end, _bytes.Length - _end)) > 0;) _end += count;
        foreach (var (mark, known) in Marks)
            if (_bytes.AsSpan(0, _end).StartsWith(mark))
            {
                (_start, encoding) = (mark.Length, known);
                break;
            }
        _decoder = encoding.GetDecoder();
    }

    /// <summary>Reads a whole file in UTF-8, or in the encoding of its byte order mark.</summary>
    internal static string ReadFile(string path, string what, int maxBytes)
    {
        using var file = File.OpenRead(path);
        if (file.Length > maxBytes) throw new InvalidDataException($"The {what} file is larger than {maxBytes >> 20} MiB.");
        try
        {
            using var reader = new StrictText(file, Cell.Utf8);
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException) { throw new InvalidDataException($"The {what} file does not match its encoding. Save it as UTF-8."); }
    }

    /// <summary>Reads at least one character, or returns 0 at the end. The other methods of TextReader build on this one.</summary>
    public override int Read(char[] buffer, int index, int count)
    {
        while (true)
        {
            if (_start == _end && !_ended)
            {
                (_start, _end) = (0, _file.Read(_bytes, 0, _bytes.Length));
                _ended = _end == 0;
            }
            // The flush at the end finds a character that is not complete.
            _decoder.Convert(_bytes, _start, _end - _start, buffer, index, count, _ended, out int used, out int written, out _);
            _start += used;
            if (written > 0 || _ended) return written;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _file.Dispose();
        base.Dispose(disposing);
    }
}
