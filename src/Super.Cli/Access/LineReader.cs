namespace Super.Cli.Access;

/// <summary>Reads lines of a file that can be larger than the memory. A line above the limit is skipped and reported.</summary>
internal sealed class LineReader(Stream stream, int limit = LineReader.MaxLine)
{
    // The forwarder never writes a record above 64 KiB. A search result can repeat its fields next to it.
    internal const int MaxLine = 1024 * 1024;

    private byte[] _buffer = new byte[64 * 1024];
    private int _start, _end;
    private bool _finished;

    internal ReadOnlyMemory<byte> Line { get; private set; }
    internal bool TooLong { get; private set; }

    internal async ValueTask<bool> ReadAsync(CancellationToken token)
    {
        TooLong = false;
        int searched = 0;
        while (true)
        {
            int length = _buffer.AsSpan(_start + searched, _end - _start - searched).IndexOf((byte)'\n');
            if (length >= 0 || _finished)
            {
                length = length >= 0 ? length + searched : _end - _start;
                if (length == 0 && _finished && _start == _end && !TooLong) return false;
                Line = TooLong || length > limit ? default : _buffer.AsMemory(_start, length);
                TooLong |= length > limit;
                _start = Math.Min(_end, _start + length + 1);
                return true;
            }
            searched = _end - _start;
            if (searched > limit)
            {
                TooLong = true;
                _start = _end = searched = 0;
            }
            else if (_end == _buffer.Length)
            {
                if (_start == 0) Array.Resize(ref _buffer, _buffer.Length * 2);
                else
                {
                    _buffer.AsSpan(_start, searched).CopyTo(_buffer);
                    (_start, _end) = (0, searched);
                }
            }
            int read = await stream.ReadAsync(_buffer.AsMemory(_end), token);
            _finished = read == 0;
            _end += read;
        }
    }
}
