namespace Super.OpenTelemetry.Activities;

/// <summary>Reads the count of rejected records, which has the same field numbers in every signal's response.</summary>
internal static class OtlpReply
{
    /// <summary>False if the body is not protobuf. The count is zero for full success and for an empty body.</summary>
    internal static bool TryRead(ReadOnlySpan<byte> body, out long rejected)
    {
        ulong count = 0;
        bool valid = Read(body, response: true, ref count);
        rejected = valid ? Math.Max(0, (long)count) : 0;
        return valid;
    }

    // Field 1 of the response is the partial success, and field 1 of that is the count. A message that occurs
    // several times is merged, so the last count holds even if another partial success follows without one.
    private static bool Read(ReadOnlySpan<byte> message, bool response, ref ulong count)
    {
        const ulong highestField = (1 << 29) - 1;
        while (message.Length > 0)
        {
            ulong value = 0;
            int size = !Varint(ref message, out ulong tag) || tag >> 3 is 0 or > highestField ? int.MaxValue : (tag & 7) switch
            {
                0 when Varint(ref message, out value) => 0,
                1 => 8,
                2 when Varint(ref message, out ulong length) && length <= int.MaxValue => (int)length,
                5 => 4,
                _ => int.MaxValue,
            };
            if (size > message.Length) return false;
            const int countTag = 1 << 3, partialSuccessTag = 1 << 3 | 2;
            if (response && tag == partialSuccessTag)
            {
                if (!Read(message[..size], response: false, ref count)) return false;
            }
            else if (!response && tag == countTag) count = value;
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
