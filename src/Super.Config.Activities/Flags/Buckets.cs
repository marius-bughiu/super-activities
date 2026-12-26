using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Super.Config.Activities.Flags;

/// <summary>
/// The hash that puts a value into a share of a rollout. It must never change, because another result moves
/// robots and items to another variant. It protects nothing.
/// </summary>
internal static class Buckets
{
    /// <summary>The CBOR bytes of a value, or null for a value that has no bucket.</summary>
    internal static byte[]? Encode(object? value)
    {
        var result = new List<byte>();
        return Write(result, value) ? result.ToArray() : null;
    }

    /// <summary>The CBOR bytes of an array with two texts.</summary>
    internal static byte[] Encode(string flagKey, string targetingKey)
    {
        var result = new List<byte> { 0x82 };
        Write(result, flagKey);
        Write(result, targetingKey);
        return result.ToArray();
    }

    private static bool Write(List<byte> target, object? value)
    {
        switch (value)
        {
            case bool flag:
                target.Add(flag ? (byte)0xF5 : (byte)0xF4);
                return true;
            case string text:
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                Head(target, 0x60, (ulong)bytes.Length);
                target.AddRange(bytes);
                return true;
            case double number when number == Math.Truncate(number) && number is >= long.MinValue and < 18446744073709551616d:
                if (number < 0) Head(target, 0x20, (ulong)(-1 - (long)number));
                else Head(target, 0, (ulong)number);
                return true;
            case double number when double.IsFinite(number):
                // The shortest form that keeps the value.
                if ((double)(Half)number == number) Bytes(target, 0xF9, (ushort)BitConverter.HalfToInt16Bits((Half)number), 2);
                else if ((float)number == number) Bytes(target, 0xFA, BitConverter.SingleToUInt32Bits((float)number), 4);
                else Bytes(target, 0xFB, BitConverter.DoubleToUInt64Bits(number), 8);
                return true;
            default:
                return false;
        }
    }

    // CBOR writes a length or a whole number in the shortest form.
    private static void Head(List<byte> target, byte type, ulong value)
    {
        if (value < 24) { target.Add((byte)(type | value)); return; }
        int size = value <= byte.MaxValue ? 1 : value <= ushort.MaxValue ? 2 : value <= uint.MaxValue ? 4 : 8;
        Bytes(target, (byte)(type | (24 + BitOperations.TrailingZeroCount(size))), value, size);
    }

    private static void Bytes(List<byte> target, byte head, ulong value, int size)
    {
        target.Add(head);
        for (int shift = (size - 1) * 8; shift >= 0; shift -= 8) target.Add((byte)(value >> shift));
    }

    /// <summary>MurmurHash3 for x86 with 32 bits and the seed 0.</summary>
    internal static uint Hash(ReadOnlySpan<byte> data)
    {
        uint hash = 0;
        int length = data.Length;
        while (data.Length >= 4)
        {
            hash = BitOperations.RotateLeft(hash ^ Mix(BinaryPrimitives.ReadUInt32LittleEndian(data)), 13) * 5 + 0xE6546B64;
            data = data[4..];
        }
        uint tail = 0;
        for (int i = data.Length - 1; i >= 0; i--) tail = (tail << 8) | data[i];
        hash ^= Mix(tail) ^ (uint)length;
        hash = (hash ^ (hash >> 16)) * 0x85EBCA6B;
        hash = (hash ^ (hash >> 13)) * 0xC2B2AE35;
        return hash ^ (hash >> 16);

        static uint Mix(uint block) => BitOperations.RotateLeft(block * 0xCC9E2D51, 15) * 0x1B873593;
    }
}
