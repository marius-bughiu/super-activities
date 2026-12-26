using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Super.Json.Activities;

namespace Super.Testing.Activities;

/// <summary>Compares a value with a golden file. A name that ends in .json selects the comparison of Compare JSON.</summary>
internal sealed class SnapshotCheck
{
    private static readonly TimeSpan PatternLimit = TimeSpan.FromSeconds(2);
    private const int MaxValue = 200;
    private const string Mark = "{scrubbed}";

    internal bool Matches { get; private init; }
    internal string Diff { get; private init; } = "";
    /// <summary>What an update writes. Values that the comparison ignores are in it.</summary>
    internal string Text { get; private init; } = "";

    internal static SnapshotCheck Run(SnapshotFile file, object actual, string[] ignoredPaths, bool ignoreArrayOrder, string[] scrubPatterns)
    {
        if (file.IsJson && scrubPatterns.Length > 0) throw new ArgumentException("ScrubPatterns is for text. Use IgnoredPaths for a .json snapshot.");
        if (!file.IsJson && (ignoredPaths.Length > 0 || ignoreArrayOrder))
            throw new ArgumentException("IgnoredPaths and IgnoreArrayOrder need a snapshot name that ends in .json.");
        return file.IsJson ? Json(file, actual, ignoredPaths, ignoreArrayOrder) : Plain(file, actual, scrubPatterns);
    }

    private static SnapshotCheck Json(SnapshotFile file, object actual, string[] ignoredPaths, bool ignoreArrayOrder)
    {
        string text = Write(JsonComparer.ToToken(actual));
        // Compare what the file would hold. A value must match the snapshot that an update made of it.
        var token = JsonComparer.ToToken(text);
        if (file.Read() is not { } golden) return Missing(file, text);
        JToken expected;
        try { expected = JsonComparer.ToToken(golden); }
        catch (ArgumentException error) { throw new InvalidDataException($"The snapshot {file.Name} is not valid JSON. {error.Message}"); }
        var differences = JsonComparer.Compare(expected, token, new() { IgnoredPaths = ignoredPaths, IgnoreArrayOrder = ignoreArrayOrder });
        var lines = new List<string>();
        foreach (var one in differences)
        {
            string pointer = one.Pointer.Length == 0 ? "(document)" : one.Pointer;
            if (one.Kind != JsonDifferenceKind.Added) lines.Add($"- {pointer}: {Compact(one.Expected!)}");
            if (one.Kind != JsonDifferenceKind.Removed) lines.Add($"+ {pointer}: {Compact(one.Actual!)}");
        }
        return new() { Matches = differences.Length == 0, Diff = TextDiff.Limit(lines), Text = text };
    }

    private static SnapshotCheck Plain(SnapshotFile file, object actual, string[] scrubPatterns)
    {
        if (actual is not string raw) throw new ArgumentException("Actual must be text unless the snapshot name ends in .json.");
        string text = Scrub(SnapshotFile.Normalize(raw), scrubPatterns);
        if (file.Read() is not { } golden) return Missing(file, text);
        // An update has written this text. Scrubbing it again must not matter, whatever the patterns match.
        if (golden == text) return new() { Matches = true, Text = text };
        // An older golden file can still contain what a new pattern replaces.
        golden = Scrub(golden, scrubPatterns);
        bool same = golden == text;
        return new() { Matches = same, Diff = same ? "" : TextDiff.Lines(golden, text), Text = text };
    }

    private static SnapshotCheck Missing(SnapshotFile file, string text) => new()
    {
        Text = text,
        Diff = $"There is no snapshot {file.Name} yet. Turn on Project Settings > Super Testing > Update snapshots and run the test from Studio."
    };

    private static string Scrub(string text, string[] patterns)
    {
        foreach (var pattern in patterns)
        {
            try { text = Regex.Replace(text, pattern, found => InMark(text, found) ? found.Value : Mark, RegexOptions.CultureInvariant | RegexOptions.Multiline, PatternLimit); }
            // Neither message may repeat the text.
            catch (RegexMatchTimeoutException) { throw new ArgumentException("A pattern in ScrubPatterns takes too long. Make it more specific."); }
            catch (ArgumentException) { throw new ArgumentException("A pattern in ScrubPatterns is not a valid regular expression."); }
        }
        return text;
    }

    // A pattern for random IDs such as \w{8} also matches inside the mark of an earlier pattern or of the golden file.
    private static bool InMark(string text, Match found)
    {
        int from = Math.Max(0, found.Index - Mark.Length + 1);
        int start = text.IndexOf(Mark, from, Math.Min(text.Length, found.Index + Mark.Length) - from, StringComparison.Ordinal);
        return start >= 0 && start <= found.Index && found.Index + found.Length <= start + Mark.Length;
    }

    private static string Write(JToken token)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        using (var json = new JsonTextWriter(writer) { Formatting = Formatting.Indented }) token.WriteTo(json);
        return SnapshotFile.Normalize(writer.ToString());
    }

    private static string Compact(JToken token)
    {
        string text = token.ToString(Formatting.None);
        return text.Length > MaxValue ? text[..MaxValue] + " (cut)" : text;
    }
}
