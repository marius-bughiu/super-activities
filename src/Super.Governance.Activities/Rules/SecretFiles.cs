using System.Text.RegularExpressions;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// SUPER-SEC-002. Reads project.json and the configuration files that ship next to the workflows.
internal static class SecretFiles
{
    internal static IEnumerable<FileFinding> Inspect(IProjectModel project, RuleSettings settings)
    {
        if (ProjectFiles.Folder(project) is not { } folder || !Directory.Exists(folder))
            yield break;
        foreach (var (file, path) in ProjectFiles.Configuration(folder))
            if (file is null)
                yield return new("this project has more files than the rule reads. Check this and later files yourself.", path, "");
            else
                foreach (var finding in Check(file, path, settings))
                    yield return finding;
    }

    // One slow or damaged file gets a finding of its own and does not hide the files after it.
    private static List<FileFinding> Check(FileInfo file, string path, RuleSettings settings)
    {
        var findings = new List<FileFinding>();
        try
        {
            if (ProjectFiles.Read(file, settings.Scanner) is { } entries)
                foreach (var entry in entries)
                    foreach (string kind in settings.Scanner.Find(entry.Value, entry.Name))
                        findings.Add(new($"hardcoded {kind} in {entry.Location}.", path, entry.Location));
            else
                findings.Add(new("could not be read and was not checked.", path, ""));
        }
        catch (RegexMatchTimeoutException)
        {
            findings.Add(new("took too long and was not checked completely.", path, ""));
        }
        return findings;
    }
}
