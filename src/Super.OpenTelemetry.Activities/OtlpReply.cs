namespace Super.OpenTelemetry.Activities;

/// <summary>Reads the count of rejected records, which has the same field numbers in every signal's response.</summary>
internal static class OtlpReply
{
    /// <summary>Zero for full success, an empty body or a body that is not protobuf.</summary>
    internal static long Rejected(ReadOnlySpan<byte> body)
    {
        var partialSuccess = Find(body, 1, out _);
        Find(partialSuccess, 1, out ulong rejected);
        return Math.Max(0, (long)rejected);
    }

    // Return the last value of a field. An unknown field is skipped and a malformed message is empty.
    private static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> message, int field, out ulong number)
    {
        ReadOnlySpan<byte> found = default;
        number = 0;
        while (message.Length > 0)
        {
            ulong value = 0;
            int size = !Varint(ref message, out ulong tag) ? int.MaxValue : (tag & 7) switch
            {
                0 when Varint(ref message, out value) => 0,
                1 => 8,
                2 when Varint(ref message, out ulong length) && length <= int.MaxValue => (int)length,
                5 => 4,
                _ => int.MaxValue,
            };
            if (size > message.Length)
            {
                number = 0;
                return default;
            }
            if (tag >> 3 == (ulong)field)
            {
                found = message[..size];
                number = value;
            }
            message = message[size..];
        }
        return found;
    }

    private static bool Varint(ref ReadOnlySpan<byte> message, out ulong value)
    {
        value = 0;
        for (int i = 0; i < Math.Min(10, message.Length); i++)
        {
            value |= (ulong)(message[i] & 0x7F) << (7 * i);
            if (message[i] >= 0x80) continue;
            message = message[(i + 1)..];
            return true;
        }
        return false;
    }
}
