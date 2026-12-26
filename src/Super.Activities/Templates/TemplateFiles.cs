using System.Text;

namespace Super.Activities;

/// <summary>Reads the template files of a project. No path and no link leads out of its folder.</summary>
internal sealed class TemplateFiles(string project)
{
    // UTF-8 needs at most three bytes for a character that counts as one here.
    private const int MaxBytes = TemplateParser.MaxLength * 3 + 3;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly string _project = Path.GetFullPath(project);

    /// <summary>Reads the path of the activity, which is relative to the project folder or a full path inside it.</summary>
    internal string? Locate(string path, out string? mistake)
    {
        if (Path.IsPathFullyQualified(path))
        {
            path = Path.GetRelativePath(_project, path);
            if (Path.IsPathFullyQualified(path)) path = "..";
        }
        return Resolve("", path, out mistake);
    }

    /// <summary>
    /// Resolves a path that is relative to the folder of another file. Works on the text only, so a template means the same
    /// on every operating system. Returns the path below the project folder with slashes.
    /// </summary>
    internal static string? Resolve(string from, string path, out string? mistake)
    {
        mistake = null;
        var steps = from.Split('/')[..^1].ToList();
        foreach (var step in path.Replace('\\', '/').Split('/'))
        {
            if (step == ".") continue;
            if (step == "..")
            {
                if (steps.Count == 0)
                {
                    mistake = $"{ValueText.Describe(path)} leads out of the project folder.";
                    return null;
                }
                steps.RemoveAt(steps.Count - 1);
            }
            // These names have another meaning on Windows, or none.
            else if (step.Length == 0 || step[^1] is '.' or ' ' || step.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0 || step.Any(char.IsControl))
            {
                mistake = $"{ValueText.Describe(path)} is not a path below the project folder. Use one such as Templates/footer.html.";
                return null;
            }
            else steps.Add(step);
        }
        return string.Join('/', steps);
    }

    internal string? Read(string file, out string? mistake)
    {
        mistake = null;
        var path = _project;
        var steps = file.Split('/');
        for (int i = 0; i < steps.Length; i++)
        {
            path = Path.Combine(path, steps[i]);
            FileSystemInfo item = i < steps.Length - 1 ? new DirectoryInfo(path) : new FileInfo(path);
            // A link can lead out of the project folder.
            if (item.LinkTarget != null) mistake = $"{ValueText.Describe(steps[i])} in the path {ValueText.Describe(file)} is a link. Use a regular file or folder.";
            else if (!item.Exists) mistake = $"The file {ValueText.Describe(file)} does not exist in the project folder.";
            else if (item is FileInfo { Length: > MaxBytes }) mistake = TemplateParser.TooLong;
            if (mistake != null) return null;
        }
        try
        {
            var text = Utf8.GetString(File.ReadAllBytes(path));
            return text.StartsWith('\uFEFF') ? text[1..] : text;
        }
        catch (DecoderFallbackException)
        {
            mistake = $"The file {ValueText.Describe(file)} is not UTF-8 text.";
            return null;
        }
    }
}
