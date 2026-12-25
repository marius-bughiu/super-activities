namespace Super.Shared;

/// <summary>
/// Finds a program by its absolute path or in PATH. Windows itself would also look in the folder of the executor
/// and in the current directory, where a project file could pass for the program.
/// </summary>
internal static class ProgramPath
{
    private static readonly char[] Separators = ['/', '\\'];

    /// <summary>The folders of PATH. An empty or relative entry would mean the current directory.</summary>
    internal static IEnumerable<string> Folders(string? path) =>
        (path ?? "").Split(Path.PathSeparator).Select(folder => folder.Trim().Trim('"')).Where(Path.IsPathFullyQualified);

    /// <summary>The full path of the program, or null if there is none.</summary>
    internal static string? Find(string program, string? path)
    {
        if (string.IsNullOrWhiteSpace(program) || program.Any(char.IsControl)) return null;
        // npm installs "npx" for Unix shells next to "npx.cmd", so a name without an extension never means that file itself.
        string[] endings = !OperatingSystem.IsWindows() ? [""]
            : [.. Path.HasExtension(program) ? [""] : Array.Empty<string>(), ".exe", ".com", ".cmd", ".bat"];
        if (Path.IsPathFullyQualified(program)) return Existing(program, endings);
        // "./tool" and "tools\tool" depend on the current directory, and "C:tool" on that of the drive.
        if (program.IndexOfAny(Separators) >= 0 || program.Contains(':') || program is "." or "..") return null;
        return Folders(path).Select(folder => Existing(Path.Combine(folder, program), endings)).FirstOrDefault(file => file != null);
    }

    /// <summary>Whether Windows runs the program through cmd.exe, which gives characters such as &amp; a meaning of their own.</summary>
    internal static bool IsBatch(string file) => OperatingSystem.IsWindows() &&
        Path.GetExtension(file).ToUpperInvariant() is ".BAT" or ".CMD";

    private static string? Existing(string file, string[] endings) =>
        endings.Select(ending => Path.GetFullPath(file + ending)).FirstOrDefault(candidate => File.Exists(candidate) && IsExecutable(candidate));

    private static bool IsExecutable(string file) => OperatingSystem.IsWindows() || PosixProcess.IsExecutable(file);
}
