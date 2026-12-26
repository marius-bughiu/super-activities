using System.Text;

namespace Super.Testing.Activities;

/// <summary>A golden file below the snapshot folder. UTF-8 without a byte order mark, LF line ends and one at the end.</summary>
internal sealed class SnapshotFile
{
    internal const string DefaultFolder = "Snapshots";
    private const string NameRule = "Use a relative path such as invoices/total.json, without \"..\" or a drive.";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly string _path;

    internal string Name { get; }
    internal bool IsJson => Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    internal SnapshotFile(string project, string? folder, string? name)
    {
        var below = Segments(string.IsNullOrWhiteSpace(folder) ? DefaultFolder : folder)
            ?? throw new ArgumentException($"{TestingSettingKeys.SnapshotFolder} must be a folder below the project.");
        var parts = Segments(name) ?? throw new ArgumentException("SnapshotName is not valid. " + NameRule);
        Name = string.Join('/', parts);
        _path = project;
        string[] steps = [.. below, .. parts];
        for (int i = 0; i < steps.Length; i++)
        {
            _path = Path.Combine(_path, steps[i]);
            FileSystemInfo item = i < steps.Length - 1 ? new DirectoryInfo(_path) : new FileInfo(_path);
            // A link can lead out of the folder.
            if (item.LinkTarget != null)
                throw new ArgumentException($"The snapshot folder or file {steps[i]} is a link. Use a regular one.");
        }
    }

    internal static string ValidateFolder(string? folder) =>
        string.IsNullOrWhiteSpace(folder) || Segments(folder) != null ? "" : "Enter a folder below the project, such as Snapshots.";

    // The same names are valid on Windows and Linux, because a project can run on both.
    private static string[]? Segments(string? path)
    {
        var parts = (path ?? "").Split('/', '\\');
        return parts.All(part => part.Length > 0 && part[^1] is not ('.' or ' ') && part[0] != ' ' &&
            part.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) < 0 && !part.Any(char.IsControl)) ? parts : null;
    }

    /// <summary>The normalized text, or null if there is no file yet.</summary>
    internal string? Read()
    {
        try { return Normalize(Utf8.GetString(File.ReadAllBytes(_path))); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (DecoderFallbackException) { throw new InvalidDataException($"The snapshot {Name} is not UTF-8 text."); }
    }

    internal void Write(string normalized)
    {
        string folder = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(folder);
        // A stopped job must not leave half a golden file.
        string draft = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(draft, normalized + "\n", Utf8);
            File.Move(draft, _path, overwrite: true);
        }
        finally { File.Delete(draft); }
    }

    /// <summary>Git and editors change line ends, the byte order mark and the last line end. None of them counts.</summary>
    internal static string Normalize(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (text.StartsWith('\uFEFF')) text = text[1..];
        return text.EndsWith('\n') ? text[..^1] : text;
    }
}
