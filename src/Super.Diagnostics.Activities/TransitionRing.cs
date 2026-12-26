using System.Buffers;
using System.Buffers.Binary;
using System.Text.Json;

namespace Super.Diagnostics.Activities;

// The recorder serializes access. Each frame is a little-endian length and one
// complete UTF-8 JSON value. Both the length and the payload may wrap.
internal sealed class TransitionRing
{
    private const int Header = sizeof(int);
    private readonly byte[] _buffer;
    private readonly int _maxCount;
    private int _head;

    internal TransitionRing(int maxCount, int maxBytes)
    {
        if (maxCount < 0) throw new ArgumentOutOfRangeException(nameof(maxCount));
        if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        _maxCount = maxCount;
        _buffer = new byte[maxBytes];
    }

    internal int Count { get; private set; }
    internal int BytesUsed { get; private set; }
    internal long Dropped { get; private set; }

    internal bool Append(ReadOnlySpan<byte> json)
    {
        // Reject before evicting. An oversized transition cannot displace useful history.
        if (_maxCount == 0 || json.IsEmpty || json.Length > _buffer.Length - Header)
        {
            Dropped++;
            return false;
        }

        int size = Header + json.Length;
        while (Count == _maxCount || _buffer.Length - BytesUsed < size)
        {
            int removed = Header + ReadLength(_head);
            _head = Advance(_head, removed);
            BytesUsed -= removed;
            Count--;
            Dropped++;
        }

        int tail = Advance(_head, BytesUsed);
        Span<byte> length = stackalloc byte[Header];
        BinaryPrimitives.WriteInt32LittleEndian(length, json.Length);
        Write(tail, length);
        Write(Advance(tail, Header), json);
        BytesUsed += size;
        Count++;
        return true;
    }

    internal void WriteTo(Utf8JsonWriter writer, int last = int.MaxValue)
    {
        writer.WriteStartArray();
        int position = _head;
        for (int remaining = Count; remaining > 0 && last > 0; remaining--)
        {
            int length = ReadLength(position);
            position = Advance(position, Header);
            if (remaining <= last)
            {
                // Only the recorder's JSON reaches this ring. At most one value
                // straddles the boundary. Give the writer both slices without a copy.
                int available = _buffer.Length - position;
                if (length <= available)
                    writer.WriteRawValue(_buffer.AsSpan(position, length), skipInputValidation: true);
                else
                {
                    var first = new Segment(_buffer.AsMemory(position));
                    var second = new Segment(_buffer.AsMemory(0, length - available), first);
                    writer.WriteRawValue(new ReadOnlySequence<byte>(first, 0, second, second.Memory.Length),
                        skipInputValidation: true);
                }
            }
            position = Advance(position, length);
        }
        writer.WriteEndArray();
    }

    /// <summary>Count a transition that must not be kept.</summary>
    internal void Skip() => Dropped++;

    /// <summary>Put back a transition that DiscardHistory counted as lost, or a shorter form of it.</summary>
    internal void Restore(ReadOnlySpan<byte> json)
    {
        if (Append(json)) Dropped--;
    }

    internal void DiscardHistory()
    {
        long lost = Dropped + Count;
        Clear();
        Dropped = lost;
    }

    internal void Clear()
    {
        _buffer.AsSpan().Clear();
        _head = Count = BytesUsed = 0;
        Dropped = 0;
    }

    private int Advance(int position, int length)
    {
        int available = _buffer.Length - position;
        return length < available ? position + length : length - available;
    }

    private void Write(int position, ReadOnlySpan<byte> bytes)
    {
        int first = Math.Min(bytes.Length, _buffer.Length - position);
        bytes[..first].CopyTo(_buffer.AsSpan(position));
        bytes[first..].CopyTo(_buffer);
    }

    private int ReadLength(int position)
    {
        int available = _buffer.Length - position;
        if (available >= Header) return BinaryPrimitives.ReadInt32LittleEndian(_buffer.AsSpan(position));
        Span<byte> length = stackalloc byte[Header];
        _buffer.AsSpan(position).CopyTo(length);
        _buffer.AsSpan(0, Header - available).CopyTo(length[available..]);
        return BinaryPrimitives.ReadInt32LittleEndian(length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        internal Segment(ReadOnlyMemory<byte> bytes, Segment? first = null)
        {
            Memory = bytes;
            if (first == null) return;
            RunningIndex = first.Memory.Length;
            first.Next = this;
        }
    }
}
