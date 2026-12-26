using System.Text;

namespace Super.Edi.Activities;

/// <summary>Reads characters from a text or a file. A byte that does not fit the encoding is an error and never a replaced character.</summary>
internal sealed class CharSource : IDisposable
{
    private readonly Stream? _file;
    private readonly Decoder? _decoder;
    private readonly byte[] _bytes = [];
    private readonly char[] _characters;
    private readonly long _limit;
    private int _firstByte, _lastByte, _position, _end;
    private long _total;
    private bool _bytesEnded;

    internal CharSource(string text, long limit = long.MaxValue)
    {
        for (int at = 0; at < text.Length; at++)
            if (char.IsSurrogate(text[at]) && !(at + 1 < text.Length && char.IsSurrogatePair(text[at], text[++at])))
                throw new InvalidDataException("The text contains half of a character.");
        _characters = text.ToCharArray();
        (_end, _total, _limit) = (_characters.Length, _characters.Length, limit);
        CheckTotal();
    }

    internal CharSource(string path, Encoding encoding, long limit = long.MaxValue)
    {
        _file = File.OpenRead(path);
        (_decoder, _limit) = (encoding.GetDecoder(), limit);
        _bytes = new byte[32 * 1024];
        _characters = new char[encoding.GetMaxCharCount(_bytes.Length)];
    }

    /// <summary>Returns the next character, or -1 at the end.</summary>
    internal int Read() => _position < _end || Fill() ? _characters[_position++] : -1;

    /// <summary>Returns the character at a small distance without reading it, or -1.</summary>
    internal int Peek(int distance = 0)
    {
        while (_position + distance >= _end)
            if (!Fill()) return -1;
        return _characters[_position + distance];
    }

    internal bool StartsWith(string text)
    {
        for (int at = 0; at < text.Length; at++)
            if (Peek(at) != text[at]) return false;
        return true;
    }

    private bool Fill()
    {
        if (_file is null || _bytesEnded) return false;
        // Peek keeps a few characters. If the rest does not fit behind them, the next call converts it.
        int kept = _end - _position;
        Array.Copy(_characters, _position, _characters, 0, kept);
        (_position, _end) = (0, kept);
        try
        {
            if (_firstByte == _lastByte)
            {
                (_firstByte, _lastByte) = (0, _file.Read(_bytes, 0, _bytes.Length));
                _bytesEnded = _lastByte == 0;
            }
            // The flush at the end finds a character that is not complete.
            _decoder!.Convert(_bytes, _firstByte, _lastByte - _firstByte, _characters, _end, _characters.Length - _end,
                _bytesEnded, out int used, out int written, out _);
            _firstByte += used;
            _end += written;
            _total += written;
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException("The file does not match its encoding. Set Encoding, for example to iso-8859-1.");
        }
        CheckTotal();
        return !_bytesEnded || _end > kept;
    }

    private void CheckTotal()
    {
        if (_total > _limit)
            throw new InvalidDataException($"The input is larger than {_limit} characters. Split it with Split EDI Interchange first.");
    }

    public void Dispose() => _file?.Dispose();
}
