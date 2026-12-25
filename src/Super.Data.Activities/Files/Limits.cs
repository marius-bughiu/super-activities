namespace Super.Data.Activities;

/// <summary>Limits for files from others. A small file can declare any size, so nothing is allocated from a declared size alone.</summary>
internal static class Limits
{
    internal const int Metadata = 64 << 20;
    internal const int PageHeader = 1 << 20;
    internal const int SchemaNodes = 10_000;
    internal const int Depth = 32;
    /// <summary>Uncompressed bytes of a Parquet page or an Avro block.</summary>
    internal const int Block = 128 << 20;
    /// <summary>Uncompressed pages of all columns that are read at the same time.</summary>
    internal const long OpenPages = 1L << 30;
    /// <summary>Converted values of dictionaries that are kept to use them again.</summary>
    internal const long KeptValues = 64L << 20;
    /// <summary>Bytes of one text or binary value, or characters of the JSON text of a nested value.</summary>
    internal const int Value = 64 << 20;
    /// <summary>Keys and items of one nested value.</summary>
    internal const int Items = 1_000_000;
    /// <summary>Text and binary data after which a batch ends.</summary>
    internal const long BatchBytes = 64L << 20;
    internal const long TableBytes = 1L << 30;
    /// <summary>Rows times columns of a table or batch. A few bytes in a file can stand for millions of equal numbers.</summary>
    internal const int TableValues = 100_000_000;

    internal static int Check(long size, long limit, string what) => size >= 0 && size <= limit ? (int)size
        : throw new InvalidDataException(size < 0 ? $"has a negative size for {what}" : $"has {what} of {size} bytes. The limit is {limit}");
}
