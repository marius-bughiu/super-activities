namespace Super.OpenTelemetry.Activities;

/// <summary>Reads the count of rejected records, which has the same field numbers in every signal's response.</summary>
internal static class OtlpReply
{
    /// <summary>False if the body is not protobuf. The count is zero for full success and for an empty body.</summary>
    internal static bool TryRead(ReadOnlySpan<byte> body, out long rejected)
    {
        bool valid = Find(body, 1, out var partialSuccess, out _) & Find(partialSuccess, 1, out _, out ulong count);
        rejected = Math.Max(0, (long)count);
        return valid;
    }

    // Read the last value of a field and skip the others. A malformed message has no value.
    private static bool Find(ReadOnlySpan<byte> message, int field, out ReadOnlySpan<byte> found, out ulong number)
    {
        found = default;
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
                found = default;
                number = 0;
                return false;
            }
            if (tag >> 3 == (ulong)field)
            {
                found = message[..size];
                number = value;
            }
            message = message[size..];
        }
        return true;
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
