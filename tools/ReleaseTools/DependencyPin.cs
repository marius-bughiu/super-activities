using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;
using NuGet.Versioning;

namespace ReleaseTools;

internal static class DependencyPin
{
    // Same tag policy as release.yml: three components, optional prerelease, no build metadata.
    private static SemanticVersion? Parse(string value) =>
        SemanticVersion.TryParse(value, out var version) && version.ToNormalizedString() == value
            ? version : null;

    internal static string Select(string repository, string tagPrefix, string releaseVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tagPrefix);
        // A workflow_dispatch dry run has no tag. Exercise the stable release policy.
        var allowPrerelease = releaseVersion.Length != 0 &&
            (Parse(releaseVersion) ?? throw new ArgumentException("Invalid release version.")).IsPrerelease;

        var start = new ProcessStartInfo("git")
        {
            ArgumentList = { "for-each-ref", "--merged=HEAD", "--format=%(refname:strip=2)", "refs/tags" },
            WorkingDirectory = repository,
            RedirectStandardOutput = true
        };
        using var git = Process.Start(start)!;
        SemanticVersion? best = null;
        while (git.StandardOutput.ReadLine() is { } tag)
        {
            if (!tag.StartsWith(tagPrefix, StringComparison.Ordinal)) continue;
            var candidate = Parse(tag[tagPrefix.Length..]);
            if (candidate == null || (candidate.IsPrerelease && !allowPrerelease)) continue;
            if (best == null || VersionComparer.VersionRelease.Compare(candidate, best) > 0)
                best = candidate;
        }
        git.WaitForExit();
        if (git.ExitCode != 0)
            throw new InvalidOperationException($"Could not list reachable tags (git exited with {git.ExitCode}).");

        var id = tagPrefix.EndsWith("-v", StringComparison.Ordinal) ? tagPrefix[..^2] : tagPrefix;
        return best?.ToNormalizedString() ?? throw new InvalidOperationException(
            $"No eligible '{tagPrefix}*' tag is reachable from HEAD. Release {id} first.");
    }

    internal static void Verify(string package, string dependency, string version)
    {
        using var archive = ZipFile.OpenRead(package);
        var spec = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        using var stream = spec.Open();
        var root = XElement.Load(stream);
        var ns = root.Name.Namespace;
        var dependencies = root.Element(ns + "metadata")?.Element(ns + "dependencies")
            ?? throw new InvalidDataException($"Missing dependencies in {spec.FullName}.");

        // NuGet supports either a flat dependency list or one list per target framework.
        var groups = dependencies.Elements(ns + "group").ToArray();
        if (groups.Length > 0 && dependencies.Elements(ns + "dependency").Any())
            throw new InvalidDataException($"Mixed flat and grouped dependencies in {spec.FullName}.");
        foreach (var group in groups.DefaultIfEmpty(dependencies))
        {
            var matches = group.Elements(ns + "dependency").Where(d =>
                string.Equals((string?)d.Attribute("id"), dependency, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1 || (string?)matches[0].Attribute("version") != version)
                throw new InvalidDataException(
                    $"Expected one {dependency} dependency with version {version} in {spec.FullName} " +
                    $"({(string?)group.Attribute("targetFramework") ?? "all frameworks"}).");
        }
    }
}
