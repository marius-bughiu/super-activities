namespace Super.Data.Activities;

/// <summary>Compression of the pages in a Parquet file.</summary>
public enum ParquetCompression
{
    /// <summary>Fast and supported by every reader. The default.</summary>
    Snappy,
    /// <summary>Smaller files at a similar speed. Needs a reader from about 2019 or later.</summary>
    Zstandard,
    /// <summary>Small files, slower to write. Supported by every reader.</summary>
    Gzip,
    /// <summary>No compression.</summary>
    None
}
