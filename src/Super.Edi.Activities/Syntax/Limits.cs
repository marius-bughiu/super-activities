namespace Super.Edi.Activities;

/// <summary>Limits for files from others. They stop before a crafted file fills the memory or the disk.</summary>
internal static class Limits
{
    /// <summary>Characters that Parse and Build keep in memory. Split and the acknowledgments read larger files as a stream.</summary>
    internal const int Characters = 64 << 20;
    internal const int SegmentCharacters = 1 << 20;
    /// <summary>Elements, components and repetitions of one parsed file.</summary>
    internal const int Values = 10_000_000;
    internal const int TableRows = 5_000_000;
    internal const int HeaderCharacters = 4_096;
    internal const int Parts = 100_000;
    internal const int Issues = 1_000;
    internal const int MapCharacters = 4 << 20;
    internal const int MapEntries = 5_000;
    internal const int MapDepth = 16;
}
