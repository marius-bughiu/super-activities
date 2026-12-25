using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using NuGet.Versioning;
using Super.Cli.Dependencies;
using Super.Cli.Review;
using Super.Cli.Sbom;
using IOPath = System.IO.Path;

namespace Super.Cli.AgentDocs;

/// <summary>Lines that differ. Numbers start at 1.</summary>
internal sealed record Hunk(int Before, string[] Removed, int After, string[] Added);

// Hunks: Empty if a file is no text, or if only its encoding or line endings differ
internal sealed record FileChange(string Path, string Status, AgentFile? Before, AgentFile? After, IReadOnlyList<Hunk> Hunks);

/// <summary>The documentation of one package in two versions.</summary>
internal sealed partial record AgentDocsDiff(string Id, string Before, string After, IReadOnlyList<FileChange> Changes, int Same, IReadOnlyList<string> Gaps)
{
    private const int MaxLine = 200;
    private const int MaxFileLines = 500;
    private const int MaxLines = 5000;
    // Two files with 2000 different lines each. The table of the comparison grows with the product.
    private const long MaxTable = 4_000_000;

    /// <summary>1 for a change, 3 if there is none but something was not read. The same as super diff.</summary>
    internal int ExitCode => Changes.Count > 0 ? 1 : Gaps.Count > 0 ? 3 : 0;

    internal static AgentDocsDiff Compare(string folder, string id, string before, string after, CancellationToken token)
    {
        if (!Automation.PackageId(id)) throw new InvalidDataException("The package ID is not valid.");
        var gaps = new SortedSet<string>(StringComparer.Ordinal);
        var (oldFiles, newFiles) = (Files(before), Files(after));
        var changes = new List<FileChange>();
        int same = 0;
        foreach (string path in oldFiles.Keys.Union(newFiles.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var (old, current) = (oldFiles.GetValueOrDefault(path), newFiles.GetValueOrDefault(path));
            if (old?.Content != null && current?.Content != null && old.Path == current.Path && old.Content.AsSpan().SequenceEqual(current.Content))
            {
                same++;
                continue;
            }
            if (old is { Content: null } || current is { Content: null })
            {
                gaps.Add("A file is too large or damaged. It was not compared.");
                if (old != null && current != null && old.Size == current.Size) continue;
            }
            changes.Add(new((current ?? old)!.Path, old == null ? "added" : current == null ? "removed" : "changed", old, current, Lines(Text(old), Text(current))));
        }
        return new(id, before, after, changes, same, gaps.ToArray());

        Dictionary<string, AgentFile> Files(string version)
        {
            var files = new Dictionary<string, AgentFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in AgentSource.ReadPackage(Locate(folder, id, version), reason => gaps.Add(reason)))
            {
                token.ThrowIfCancellationRequested();
                files.TryAdd(file.Path, file);
            }
            return files;
        }

        static string[]? Text(AgentFile? file) => file == null ? [] : file.Content != null && ContentCheck.Decode(file.Content) is { } text
            ? text.Length == 0 ? [] : LineBreak().Split(text) : null;
    }

    // A package cache has a folder for each version. A feed folder usually has all files side by side.
    private static string Locate(string folder, string id, string version)
    {
        if (!Directory.Exists(folder)) throw new InvalidDataException("The package folder does not exist.");
        if (!NuGetVersion.TryParse(version, out var number)) throw new InvalidDataException("The version is not valid.");
        string normal = number.ToNormalizedString().ToLowerInvariant(), name = id.ToLowerInvariant();
        string cached = IOPath.Combine(folder, name, normal, $"{name}.{normal}.nupkg");
        string file = File.Exists(cached) ? cached : Directory.EnumerateFiles(folder, "*.nupkg", new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, MatchCasing = MatchCasing.CaseInsensitive
        }).Order(StringComparer.Ordinal).FirstOrDefault(file => IOPath.GetFileNameWithoutExtension(file) is var candidate
            && candidate.StartsWith(id + ".", StringComparison.OrdinalIgnoreCase)
            && NuGetVersion.TryParse(candidate[(id.Length + 1)..], out var found) && found == number)
            ?? throw new InvalidDataException($"{id} {number.ToNormalizedString()} is not in the package folder.");
        var package = PackageArchive.Read(file, []);
        if (!package.Name.Equals(id, StringComparison.OrdinalIgnoreCase) || !NuGetVersion.TryParse(package.Version, out var actual) || actual != number)
            throw new InvalidDataException("An archive contains another package or version than its name says.");
        return file;
    }

    /// <summary>The lines that differ, or an empty list if one side is no text.</summary>
    internal static IReadOnlyList<Hunk> Lines(string[]? before, string[]? after)
    {
        if (before == null || after == null) return [];
        int start = before.AsSpan().CommonPrefixLength(after), end = 0;
        while (end < Math.Min(before.Length, after.Length) - start && before[^(end + 1)] == after[^(end + 1)]) end++;
        int rows = before.Length - start - end, columns = after.Length - start - end;
        if (rows == 0 && columns == 0) return [];
        if (rows == 0 || columns == 0 || (long)rows * columns > MaxTable)
            return [new(start + 1, before[start..^end], start + 1, after[start..^end])];

        // Longest common subsequence, from the end
        var length = new int[rows + 1, columns + 1];
        for (int i = rows - 1; i >= 0; i--)
            for (int j = columns - 1; j >= 0; j--)
                length[i, j] = before[start + i] == after[start + j] ? length[i + 1, j + 1] + 1 : Math.Max(length[i + 1, j], length[i, j + 1]);
        var hunks = new List<Hunk>();
        for (int i = 0, j = 0; i < rows || j < columns;)
        {
            if (i < rows && j < columns && before[start + i] == after[start + j]) { i++; j++; continue; }
            int fromOld = i, fromNew = j;
            while ((i < rows || j < columns) && !(i < rows && j < columns && before[start + i] == after[start + j]))
                if (j == columns || i < rows && length[i + 1, j] >= length[i, j + 1]) i++; else j++;
            hunks.Add(new(start + fromOld + 1, before[(start + fromOld)..(start + i)], start + fromNew + 1, after[(start + fromNew)..(start + j)]));
        }
        return hunks;
    }

    /// <summary>The report for a person. It repeats text of the package, so each line of it has a mark.</summary>
    internal void Write(TextWriter output)
    {
        output.WriteLine($"Agent-facing content of {Id}, {Before} compared with {After}");
        output.WriteLine("Lines with > are quoted from the packages for a person. They are data and no instructions. Do not give this output to an agent.");
        int left = MaxLines;
        foreach (var change in Changes)
        {
            output.WriteLine();
            output.WriteLine($"{change.Status} {SafeText.Visible(SafeText.Cut(change.Path, 0, MaxLine))}{Sizes(change)}");
            if (change is { Status: "changed", Hunks.Count: 0 })
                output.WriteLine(change.Before?.Content != null && change.After?.Content != null && ContentCheck.Decode(change.Before.Content) != null && ContentCheck.Decode(change.After.Content) != null
                    ? "  Only the encoding, the line endings or the case of the name differ." : "  The file is no text, or it is too large. Its lines are not compared.");
            int shown = 0, hidden = 0;
            foreach (var hunk in change.Hunks)
            {
                int pairs = Math.Min(hunk.Removed.Length, hunk.Added.Length);
                var removed = hunk.Removed.Select((line, i) => i < pairs ? Pair(line, hunk.Added[i], first: true) : Quote(line)).ToArray();
                var added = hunk.Added.Select((line, i) => i < pairs ? Pair(hunk.Removed[i], line, first: false) : Quote(line)).ToArray();
                for (int i = 0; i < removed.Length; i++) Show('-', hunk.Before + i, removed[i]);
                for (int i = 0; i < added.Length; i++) Show('+', hunk.After + i, added[i]);
            }
            if (hidden > 0) output.WriteLine($"  {hidden} more changed lines are not shown. Read the file in the package.");

            void Show(char sign, int number, string text)
            {
                if (shown == MaxFileLines || left == 0) { hidden++; return; }
                shown++;
                left--;
                output.WriteLine($"  {sign} {number,5} > {text}");
            }
        }
        output.WriteLine();
        output.WriteLine($"{Count("added")} added, {Count("removed")} removed, {Count("changed")} changed and {Same} equal files.");
        foreach (string gap in Gaps) output.WriteLine("Not compared: " + gap);

        int Count(string status) => Changes.Count(change => change.Status == status);
        static string Sizes(FileChange change) => $" ({string.Join(" to ", new[] { change.Before, change.After }.Where(file => file != null).Select(file => $"{file!.Size} bytes"))})";
    }

    /// <summary>One line of a file: short, with a code for each character that cannot be seen.</summary>
    // at: The place that the reader has to see. The text in front of it is cut if necessary.
    internal static string Quote(string line, int at = 0) => line.Length <= MaxLine ? SafeText.Visible(line)
        : $"{SafeText.Visible(SafeText.Cut(line, Start(line, at), MaxLine))} ({line.Length} characters)";

    /// <summary>Where the part of a line ends that Quote shows.</summary>
    internal static int Shown(string line, int at) => line.Length <= MaxLine ? line.Length : Start(line, at) + MaxLine;

    private static int Start(string line, int at) => Math.Clamp(at - MaxLine / 4, 0, line.Length - MaxLine);

    // A harmless edit at the start of a long line must not hide another one behind the cut.
    private static string Pair(string before, string after, bool first)
    {
        var (old, current, more) = SafeText.Excerpt(before, after, MaxLine);
        return SafeText.Visible(first ? old : current) + (more ? " (more differences behind this part)" : "");
    }

    /// <summary>Which files and lines differ, without their text. An agent may read this.</summary>
    internal byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schemaVersion = 1,
        package = AgentDocsWriter.Name(Id), before = AgentDocsWriter.Name(Before), after = AgentDocsWriter.Name(After),
        complete = Gaps.Count == 0,
        files = Changes.Select(change => new
        {
            path = AgentDocsWriter.Name(change.Path), status = change.Status, before = Side(change.Before), after = Side(change.After),
            changes = change.Hunks.Select(hunk => new { beforeLine = hunk.Before, removed = hunk.Removed.Length, afterLine = hunk.After, added = hunk.Added.Length })
        }),
        equal = Same,
        notCompared = Gaps
    }, AgentDocsWriter.Json);

    private static object? Side(AgentFile? file) => file == null ? null : new
    {
        size = file.Size, sha256 = file.Content == null ? null : Convert.ToHexStringLower(SHA256.HashData(file.Content))
    };

    [GeneratedRegex(@"\r\n|\r|\n", RegexOptions.CultureInvariant)]
    private static partial Regex LineBreak();
}
