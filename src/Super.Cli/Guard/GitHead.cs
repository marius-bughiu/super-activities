namespace Super.Cli.Guard;

/// <summary>Reads the current commit from the repository files. Starting Git would cost more than the whole check.</summary>
internal static class GitHead
{
    private const int MaxBytes = 4 * 1024 * 1024;

    internal static string? Read(string? folder)
    {
        try
        {
            if (folder == null || !Path.IsPathFullyQualified(folder)) return null;
            for (var part = new DirectoryInfo(folder); part != null; part = part.Parent)
            {
                string git = Path.Combine(part.FullName, ".git");
                // A worktree or a submodule has a file that names the real folder.
                if (File.Exists(git) && Text(git) is { } link && link.StartsWith("gitdir: ", StringComparison.Ordinal))
                    git = Path.GetFullPath(link[8..], part.FullName);
                if (!Directory.Exists(git)) continue;

                if (Text(Path.Combine(git, "HEAD")) is not { } head) return null;
                if (!head.StartsWith("ref: ", StringComparison.Ordinal)) return Commit(head);
                string name = head[5..];
                if (!name.StartsWith("refs/", StringComparison.Ordinal) || name.Contains("..", StringComparison.Ordinal)) return null;
                string shared = Text(Path.Combine(git, "commondir")) is { } common ? Path.GetFullPath(common, git) : git;
                return Commit(Text(Path.Combine(git, name)) ?? Text(Path.Combine(shared, name)) ?? Packed(shared, name));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }

    private static string? Packed(string folder, string name) =>
        Text(Path.Combine(folder, "packed-refs"))?.Split('\n')
            .FirstOrDefault(line => line.TrimEnd('\r').EndsWith(" " + name, StringComparison.Ordinal))?.Split(' ')[0];

    private static string? Text(string path)
    {
        var file = new FileInfo(path);
        return file.Exists && file.Length <= MaxBytes ? File.ReadAllText(path).Trim() : null;
    }

    private static string? Commit(string? text) =>
        text is { Length: 40 or 64 } && text.All(char.IsAsciiHexDigitLower) ? text : null;
}
