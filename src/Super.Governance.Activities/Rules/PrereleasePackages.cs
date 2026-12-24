using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// SUPER-SUP-002. The model does not show versions, so the rule reads project.json. Only the policy
// knows which projects are in production.
internal static class PrereleasePackages
{
    private const string File = "project.json";

    internal static IEnumerable<FileFinding> Inspect(IProjectModel project, RuleSettings settings)
    {
        if (settings.ProductionProjects.Count == 0 || ProjectFiles.Folder(project) is null)
            yield break;
        if (ProjectFiles.ReadManifest(project) is not { } manifest)
        {
            yield return new("the file could not be read. Check its versions yourself.", File, "");
            yield break;
        }
        if (!settings.ProductionProjects.Any(pattern => RuleSettings.Matches(pattern, manifest.Name)))
            yield break;
        foreach (var (name, version) in manifest.Dependencies.Where(dependency => IsPrerelease(dependency.Value)))
            yield return new($"{name} {version} is a prerelease version in a production project.", File, name);
    }

    // A label follows a hyphen, as in [1.2.3-beta] or 1.0.0-*. Build metadata after a plus can have a hyphen too.
    private static bool IsPrerelease(string range) =>
        range.Split(',', '[', ']', '(', ')').Any(version => version.Split('+')[0].Contains('-'));
}
