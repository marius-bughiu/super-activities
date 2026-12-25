using System.Text;

namespace Super.Cli.Access;

/// <summary>Reads comma-separated records as RFC 4180 describes them. A quoted value can span lines.</summary>
internal sealed class CsvReader(TextReader reader)
{
    internal const int MaxRecord = 1024 * 1024;

    private readonly char[] _buffer = new char[64 * 1024];
    private int _next, _end;

    /// <summary>The values of the next record, or null at the end.</summary>
    internal async ValueTask<List<string>?> ReadAsync(CancellationToken token)
    {
        var values = new List<string>();
        var value = new StringBuilder();
        bool quoted = false, closed = false, any = false;
        int size = 0;
        while (true)
        {
            if (_next == _end)
            {
                (_next, _end) = (0, await reader.ReadAsync(_buffer, token));
                if (_end == 0)
                {
                    if (quoted) throw new InvalidDataException("A quoted value has no end.");
                    if (!any) return null;
                    values.Add(value.ToString());
                    return values;
                }
            }
            char c = _buffer[_next++];
            any = true;
            // One missing quote would otherwise read the rest of the file into memory.
            if (++size > MaxRecord) throw new InvalidDataException("A record is longer than 1 Mi characters.");
            if (quoted)
            {
                if (c == '"') (quoted, closed) = (false, true);
                else value.Append(c);
            }
            else if (c == '"' && (closed || value.Length == 0))
            {
                // A second quote right after the closing one stands for a quote in the value.
                if (closed) value.Append('"');
                (quoted, closed) = (true, false);
            }
            else if (c == ',')
            {
                values.Add(value.ToString());
                value.Clear();
                closed = false;
            }
            else if (c == '\n')
            {
                if (value.Length > 0 && value[^1] == '\r' && !closed) value.Length--;
                values.Add(value.ToString());
                return values;
            }
            else if (c != '\r' || !closed) value.Append(c);
        }
    }
}
