namespace Super.Shared;

/// <summary>A line was longer than the reader allows.</summary>
internal sealed class LineTooLongException() : IOException("A line exceeds the size limit.");

/// <summary>Reads lines of a program or a server that could send one without an end.</summary>
/// <param name="stream">Where the lines come from.</param>
/// <param name="limit">Most bytes of a line.</param>
/// <param name="anyBreak">Whether a carriage return ends a line on its own, as in a stream of server-sent events.</param>
internal sealed class LineReader(Stream stream, int limit, bool anyBreak = false)
{
    private byte[] _buffer = new byte[8192];
    private int _start, _end;
    private bool _afterReturn;

    /// <summary>The bytes of the next line without its line break. They are valid until the next call. Null at the end.</summary>
    internal async ValueTask<ReadOnlyMemory<byte>?> ReadAsync(CancellationToken cancellation)
    {
        int seen = 0;
        while (true)
        {
            // The line was handed over at its carriage return, without waiting for a line feed that belongs to it.
            if (_afterReturn && _start < _end)
            {
                if (_buffer[_start] == '\n') _start++;
                _afterReturn = false;
            }
            var unseen = _buffer.AsSpan(_start + seen, _end - _start - seen);
            int found = anyBreak ? unseen.IndexOfAny((byte)'\n', (byte)'\r') : unseen.IndexOf((byte)'\n');
            if (found >= 0)
            {
                int length = seen + found;
                var line = _buffer.AsMemory(_start, length);
                _afterReturn = anyBreak && _buffer[_start + length] == '\r';
                _start += length + 1;
                if (length > limit) throw new LineTooLongException();
                return line.Length > 0 && line.Span[^1] == '\r' ? line[..^1] : line;
            }
            seen = _end - _start;
            if (seen > limit) throw new LineTooLongException();
            if (_start > 0)
            {
                Buffer.BlockCopy(_buffer, _start, _buffer, 0, seen);
                (_start, _end) = (0, seen);
            }
            if (_end == _buffer.Length) Array.Resize(ref _buffer, _buffer.Length * 2);
            int count = await stream.ReadAsync(_buffer.AsMemory(_end), cancellation).ConfigureAwait(false);
            if (count > 0) { _end += count; continue; }
            if (seen == 0) return null;
            _start = _end;
            return _buffer.AsMemory(0, seen);
        }
    }
}
