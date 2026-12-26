namespace Super.Data.Activities;

/// <summary>CRC-32 of ISO 3309, as in gzip. Parquet pages and Snappy blocks of Avro carry it to find damage, not tampering.</summary>
internal static class Crc32
{
    private static readonly uint[] Table = [.. Enumerable.Range(0, 256).Select(index =>
    {
        uint value = (uint)index;
        for (int bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? value >> 1 ^ 0xEDB88320 : value >> 1;
        return value;
    })];

    internal static uint Compute(ReadOnlySpan<byte> data, uint previous = 0)
    {
        uint crc = ~previous;
        foreach (byte one in data) crc = Table[(byte)(crc ^ one)] ^ crc >> 8;
        return ~crc;
    }
}
