namespace Super.Cli;

/// <summary>The file behind --repos. It has one repository per line. Empty lines and lines with # do not count.</summary>
internal static class RepositoryList
{
    /// <summary>Full paths of the local roots. A relative path starts at the folder of the list.</summary>
    internal static string[] Read(string file) => Read(file, static _ => false).Select(entry => entry.Repository).ToArray();

    // isAddress: Lines that stay as they are, because they are no path
    internal static (int Line, string Repository)[] Read(string file, Func<string, bool> isAddress)
    {
        file = Path.GetFullPath(file);
        var roots = File.ReadLines(file).Select((line, index) => (Line: index + 1, Text: line.Trim()))
            .Where(entry => entry.Text.Length > 0 && !entry.Text.StartsWith('#'))
            .Select(entry => (entry.Line, Repository: isAddress(entry.Text) ? entry.Text
                : Path.TrimEndingDirectorySeparator(Path.GetFullPath(entry.Text, Path.GetDirectoryName(file)!))))
            .ToArray();
        if (roots.Length == 0 || roots.DistinctBy(entry => entry.Repository, StringComparer.OrdinalIgnoreCase).Count() != roots.Length)
            throw new InvalidDataException("List each local Git root exactly once.");
        return roots;
    }
}
