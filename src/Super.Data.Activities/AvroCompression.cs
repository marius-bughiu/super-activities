namespace Super.Data.Activities;

/// <summary>Compression of the blocks in an Avro file.</summary>
public enum AvroCompression
{
    /// <summary>Supported by every Avro reader. The default.</summary>
    Deflate,
    /// <summary>Faster, with larger files.</summary>
    Snappy,
    /// <summary>Small and fast. Older readers do not support it.</summary>
    Zstandard,
    /// <summary>No compression.</summary>
    None
}
