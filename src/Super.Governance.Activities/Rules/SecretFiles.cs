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
            else if (ProjectFiles.Read(file) is not { } entries)
                yield return new("could not be read and was not checked.", path, "");
            else
                foreach (var entry in entries)
                    foreach (string kind in settings.Scanner.Find(entry.Value, entry.Name))
                        yield return new($"hardcoded {kind} in {entry.Location}.", path, entry.Location);
    }
}
