using Super.Cli.Review;

namespace Super.Cli.Scan;

/// <summary>Text of the scanned files for a report. A name can hold a secret, and it can try to change how the report looks.</summary>
internal static class ScanText
{
    private const int Limit = 300;

    internal static string Clean(string text)
    {
        // The detectors must see the whole text. After the cut, a part of a secret has no known format.
        string safe = SafeText.Whole(text);
        return SafeText.Visible(SafeText.Cut(safe, 0, Limit));
    }

    /// <summary>A file with its folders. Each part is checked, because the whole path hides a secret at the start of a name.</summary>
    internal static string Path(string path) => string.Join('/', path.Split('/').Select(Clean));
}
