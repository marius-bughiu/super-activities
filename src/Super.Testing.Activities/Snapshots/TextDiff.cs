namespace Super.Testing.Activities;

/// <summary>Writes the differences of two texts the way a unified diff does. "-" is the snapshot and "+" the new text.</summary>
internal static class TextDiff
{
    private const int Context = 2;
    private const int MaxLines = 200;
    private const int MaxWidth = 500;
    // Cells of the comparison table. More changed lines are shown as one block.
    private const int MaxCells = 4_000_000;

    internal static string Lines(string expected, string actual)
    {
        string[] left = expected.Split('\n'), right = actual.Split('\n');
        int start = 0, end = 0;
        while (start < left.Length && start < right.Length && left[start] == right[start]) start++;
        while (end < left.Length - start && end < right.Length - start && left[^(end + 1)] == right[^(end + 1)]) end++;

        var lines = new List<(char Mark, string Text, int Number)>();
        for (int i = Math.Max(0, start - Context); i < start; i++) lines.Add((' ', left[i], i + 1));
        Middle(left[start..^end], right[start..^end], start, lines);
        for (int i = 0; i < Math.Min(Context, end); i++) lines.Add((' ', left[left.Length - end + i], left.Length - end + i + 1));

        // Leave out equal lines that are not next to a change.
        var changes = lines.Select((line, i) => line.Mark != ' ' ? i : -1).Where(i => i >= 0).ToList();
        var output = new List<string>();
        int last = -1, near = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            while (near < changes.Count - 1 && changes[near] + Context < i) near++;
            if (Math.Abs(changes[near] - i) > Context) continue;
            if (last < 0 || last != i - 1) output.Add($"@@ line {lines[i].Number} @@");
            output.Add($"{lines[i].Mark} {lines[i].Text}");
            last = i;
        }
        return Limit(output);
    }

    /// <summary>Joins the lines and cuts a diff that nobody would read to its end.</summary>
    internal static string Limit(IReadOnlyList<string> lines)
    {
        var shown = lines.Take(MaxLines).Select(line => line.Length > MaxWidth ? line[..MaxWidth] + " (cut)" : line);
        return string.Join("\n", lines.Count > MaxLines ? shown.Append($"({lines.Count - MaxLines} more lines)") : shown);
    }

    // The longest common subsequence of the lines between the equal start and end.
    private static void Middle(string[] left, string[] right, int offset, List<(char, string, int)> lines)
    {
        int width = right.Length + 1;
        var common = (long)(left.Length + 1) * width <= MaxCells ? new int[(left.Length + 1) * width] : null;
        if (common != null)
        {
            for (int i = left.Length - 1; i >= 0; i--)
                for (int j = right.Length - 1; j >= 0; j--)
                    common[i * width + j] = left[i] == right[j] ? common[(i + 1) * width + j + 1] + 1
                        : Math.Max(common[(i + 1) * width + j], common[i * width + j + 1]);
        }
        int a = 0, b = 0;
        while (a < left.Length || b < right.Length)
        {
            if (common != null && a < left.Length && b < right.Length && left[a] == right[b])
            {
                lines.Add((' ', left[a], offset + a + 1));
                a++;
                b++;
            }
            else if (a < left.Length && (b == right.Length || common == null || common[(a + 1) * width + b] >= common[a * width + b + 1]))
                lines.Add(('-', left[a], offset + ++a));
            else lines.Add(('+', right[b], offset + ++b));
        }
    }
}
