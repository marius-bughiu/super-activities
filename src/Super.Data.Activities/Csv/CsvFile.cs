using System.Globalization;
using System.Text;

namespace Super.Data.Activities;

/// <summary>Text of a CSV field. Quotes tell an empty text from a missing value.</summary>
internal readonly record struct CsvField(string Text, bool Quoted);

/// <summary>Reads CSV as RFC 4180 describes it, one record at a time.</summary>
internal sealed class CsvReader(TextReader input, char delimiter, CancellationToken cancellation = default)
{
    private readonly char[] _buffer = new char[16 * 1024];
    private readonly StringBuilder _text = new();
    private int _start, _length;

    /// <summary>Line in which the current record starts.</summary>
    internal long Line { get; private set; } = 1;
    private long _nextLine = 1;

    /// <summary>Opens a file with a byte order mark, or in the named encoding. The default is UTF-8. Invalid bytes are an error.</summary>
    internal static TextReader Open(string path, string? encoding)
    {
        Encoding chosen;
        if (string.IsNullOrWhiteSpace(encoding)) chosen = Cell.Utf8;
        else
        {
            try { chosen = CodePagesEncodingProvider.Instance.GetEncoding(encoding, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback) ??
                Encoding.GetEncoding(encoding, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback); }
            catch (ArgumentException) { throw new ArgumentException($"The encoding '{encoding}' is not known. Use a name such as utf-8 or windows-1252."); }
        }
        return new StrictText(File.OpenRead(path), chosen);
    }

    /// <summary>Reads the next record. Returns false at the end of the file.</summary>
    internal bool Read(List<CsvField> record)
    {
        record.Clear();
        Line = _nextLine;
        if (Peek() < 0) return false;
        while (true)
        {
            _text.Clear();
            bool quoted = Peek() == '"';
            if (quoted) ReadQuoted();
            else
                for (int next; (next = Peek()) >= 0 && next != delimiter && next is not ('\r' or '\n');)
                {
                    if (next == '"') throw Fail("has a quote inside a field without quotes");
                    Append();
                }
            record.Add(new(_text.ToString(), quoted));
            if (record.Count > Limits.SchemaNodes) throw Fail($"has more than {Limits.SchemaNodes} fields");
            int end = Take();
            if (end == delimiter) continue;
            if (end == '\r' && Peek() == '\n') Take();
            else if (end >= 0 && end is not ('\r' or '\n')) throw Fail("has text behind the closing quote of a field");
            _nextLine++;
            return true;
        }
    }

    private void ReadQuoted()
    {
        Take();
        while (true)
        {
            int next = Peek();
            if (next < 0) throw Fail("has a quote without an end");
            if (next == '\n') _nextLine++;
            if (next != '"')
            {
                Append();
                continue;
            }
            Take();
            if (Peek() != '"') return;
            Append();
        }
    }

    private void Append()
    {
        if (_text.Length >= Limits.Value) throw Fail($"has a field with more than {Limits.Value} characters");
        _text.Append((char)Take());
    }

    private int Peek()
    {
        if (_start < _length) return _buffer[_start];
        cancellation.ThrowIfCancellationRequested();
        try { _length = input.Read(_buffer, 0, _buffer.Length); }
        catch (DecoderFallbackException) { throw Fail("has bytes that do not match its encoding. Check Encoding and the byte order mark"); }
        _start = 0;
        return _length == 0 ? -1 : _buffer[0];
    }

    private int Take()
    {
        int next = Peek();
        if (next >= 0) _start++;
        return next;
    }

    internal FormatException Fail(string problem) => new(string.Create(CultureInfo.InvariantCulture, $"Line {Line}: the CSV file {problem}."));
}

/// <summary>Writes CSV as RFC 4180 describes it. An empty text gets quotes, so that it stays different from a missing value.</summary>
internal sealed class CsvWriter(TextWriter output, char delimiter)
{
    internal void Write(IReadOnlyList<string?> record)
    {
        for (int i = 0; i < record.Count; i++)
        {
            if (i > 0) output.Write(delimiter);
            if (record[i] is not { } text) continue;
            bool quote = text.Length == 0 || text[0] == ' ' || text[^1] == ' ' || text.AsSpan().IndexOfAny('"', '\r', '\n') >= 0 || text.Contains(delimiter);
            if (!quote) output.Write(text);
            else
            {
                output.Write('"');
                output.Write(text.Replace("\"", "\"\""));
                output.Write('"');
            }
        }
        output.Write("\r\n");
    }
}
