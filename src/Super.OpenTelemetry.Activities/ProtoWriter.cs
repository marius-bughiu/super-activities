using System.Buffers.Binary;
using System.Text;

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// The part of the protobuf wire format that OTLP messages need. The caller supplies field numbers
/// and leaves out default values.
/// </summary>
internal sealed class ProtoWriter
{
    private const int VarintType = 0, Fixed64Type = 1, LengthType = 2, Fixed32Type = 5;
    private byte[] _buffer = new byte[1024];

    internal int Length { get; private set; }
    internal ReadOnlySpan<byte> Written => _buffer.AsSpan(0, Length);

    internal void Varint(int field, ulong value)
    {
        Raw((uint)(field << 3 | VarintType));
        Raw(value);
    }

    internal void Fixed32(int field, uint value)
    {
        Raw((uint)(field << 3 | Fixed32Type));
        BinaryPrimitives.WriteUInt32LittleEndian(Reserve(sizeof(uint)), value);
    }

    internal void Fixed64(int field, ulong value)
    {
        Raw((uint)(field << 3 | Fixed64Type));
        BinaryPrimitives.WriteUInt64LittleEndian(Reserve(sizeof(ulong)), value);
    }

    internal void Bytes(int field, ReadOnlySpan<byte> value)
    {
        Raw((uint)(field << 3 | LengthType));
        Raw((uint)value.Length);
        Append(value);
    }

    // Unpaired surrogates become U+FFFD. A receiver may reject text that is not valid UTF-8.
    internal void Text(int field, string value)
    {
        Raw((uint)(field << 3 | LengthType));
        int size = Encoding.UTF8.GetByteCount(value);
        Raw((uint)size);
        Encoding.UTF8.GetBytes(value, Reserve(size));
    }

    /// <summary>Start a nested message and pass the result to <see cref="End"/> after its last field.</summary>
    internal int Begin(int field)
    {
        Raw((uint)(field << 3 | LengthType));
        Reserve(1);
        return Length;
    }

    /// <summary>Write the length of a nested message. Most fit in the byte that Begin left free.</summary>
    internal void End(int start)
    {
        uint size = (uint)(Length - start);
        int more = Size(size) - 1;
        if (more > 0)
        {
            Reserve(more);
            _buffer.AsSpan(start, (int)size).CopyTo(_buffer.AsSpan(start + more));
        }
        Encode(size, _buffer.AsSpan(start - 1));
    }

    /// <summary>Append fields that another writer encoded.</summary>
    internal void Append(ReadOnlySpan<byte> encoded) => encoded.CopyTo(Reserve(encoded.Length));

    /// <summary>Forget the first bytes and keep the rest.</summary>
    internal void RemoveStart(int count)
    {
        _buffer.AsSpan(count, Length - count).CopyTo(_buffer);
        Length -= count;
    }

    private void Raw(ulong value) => Encode(value, Reserve(Size(value)));

    private static int Size(ulong value)
    {
        int size = 1;
        while ((value >>= 7) != 0) size++;
        return size;
    }

    private static void Encode(ulong value, Span<byte> target)
    {
        int i = 0;
        for (; value > 0x7F; value >>= 7) target[i++] = (byte)(value | 0x80);
        target[i] = (byte)value;
    }

    private Span<byte> Reserve(int size)
    {
        int start = Length;
        if (_buffer.Length - start < size) Array.Resize(ref _buffer, Math.Max(start + size, 2 * _buffer.Length));
        Length = start + size;
        return _buffer.AsSpan(start, size);
    }
}
