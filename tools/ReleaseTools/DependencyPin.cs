using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NuGet.Versioning;

namespace ReleaseTools;

internal static class DependencyPin
{
    // Same tag policy as release.yml: three components, optional prerelease, no build metadata.
    private static SemanticVersion? Parse(string value) =>
        SemanticVersion.TryParse(value, out var version) && version.ToNormalizedString() == value
            ? version : null;

    internal static string Select(string repository, string tagPrefix, string releaseVersion, bool checkSource = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tagPrefix);
        if (checkSource && !Regex.IsMatch(tagPrefix, @"\AM\.Super(?:\.[A-Z][A-Za-z0-9]*)+-v\z"))
            throw new ArgumentException("Expected a sibling tag prefix such as M.Super.Extensions-v.");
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
        var version = best?.ToNormalizedString() ?? throw new InvalidOperationException(
            $"No eligible '{tagPrefix}*' tag is reachable from HEAD. Release {id} first.");
        if (checkSource)
        {
            var tag = tagPrefix + version;
            var path = "src/" + id["M.".Length..];
            // Keep in sync with release.py. PackAsTool ships its referenced project outputs too.
            const string shared = ":(glob)src/Shared/*.cs", analyzer = ":(glob)src/Shared/Analyzer/*.cs",
                redaction = ":(glob)src/Shared/Redaction/*.cs", secrets = ":(glob)src/Shared/Secrets/*.cs",
                oauth = ":(glob)src/Shared/OAuth/*.cs", oauthClient = ":(glob)src/Shared/OAuthClient/*.cs",
                scopes = ":(glob)src/Shared/Scopes/*.cs", chain = ":(glob)src/Shared/Chain/*.cs",
                business = ":(glob)src/Shared/Business/*.cs", azure = ":(glob)src/Shared/Azure/*.cs", formats = "src/Shared/Secrets/SecretFormats.cs",
                files = ":(glob)src/Shared/Files/*.cs", yaml = ":(glob)src/Shared/Yaml/*.cs", native = ":(glob)src/Shared/Native/*.cs",
                policy = ":(glob)src/Shared/Policy/*.cs", guardrails = ":(glob)src/Shared/Guardrails/*.cs";
            string[] inputs = id switch
            {
                "M.Super.Extensions" => [path, shared, analyzer, redaction, policy],
                "M.Super.Extensions.Abstractions" => [path, formats],
                "M.Super.DataProtection.Activities" => [path, redaction],
                "M.Super.Governance.Activities" => [path, shared, analyzer, secrets,
                    "src/Shared/Processes/PackageLauncher.cs", "src/Shared/Policy/McpServerList.cs"],
                "M.Super.Guardrails.Activities" => [path, guardrails],
                "M.Super.Activities" or "M.Super.Testing.Activities" => [path, business],
                "M.Super.Json.Activities" => [path, business, files],
                "M.Super.Banking.Activities" => [path, files],
                "M.Super.Config.Activities" => [path, yaml],
                "M.Super.Data.Activities" => [path, files, yaml],
                "M.Super.Edi.Activities" => [path, files],
                "M.Super.Http.Activities" => [path, oauth, oauthClient, "src/Shared/Cloud/AwsSignature.cs"],
                "M.Super.Audit.Activities" => [path, oauth, oauthClient, azure, chain, ":(glob)src/Shared/Cloud/*.cs"],
                "M.Super.Siem.Activities" => [path, oauth, oauthClient, azure],
                "M.Super.Coordination.Activities" => [path, business, scopes, native],
                "M.Super.Messaging.Activities" => [path, scopes],
                "M.Super.Messaging.Kafka.Activities" => [path, native],
                "M.Super.CodingAgents.Activities" => [path, scopes, ":(glob)src/Shared/Processes/*.cs"],
                "M.Super.Mcp.Activities" => [path, oauth, scopes, ":(glob)src/Shared/Processes/*.cs"],
                "M.Super.Cli" => [path, shared, policy, "src/Super.Extensions.Core", "src/Super.Extensions.Abstractions", secrets, chain,
                    "src/Shared/Redaction/RedactedText.cs", guardrails],
                _ => [path]
            };
            if (Changed(repository, tag, inputs))
            {
                var api = Changed(repository, tag, $"{path}/PublicAPI.Shipped.txt", $"{path}/PublicAPI.Unshipped.txt");
                throw new InvalidOperationException(
                    $"{(api ? "Public API files in " : "")}{path} changed since {tag}. Release {id} first.");
            }
        }
        return version;
    }

    private static bool Changed(string repository, string tag, params string[] paths)
    {
        var start = new ProcessStartInfo("git")
        {
            ArgumentList = { "diff", "--quiet", $"refs/tags/{tag}", "HEAD", "--" },
            WorkingDirectory = repository
        };
        foreach (var path in paths) start.ArgumentList.Add(path);
        using var git = Process.Start(start)!;
        git.WaitForExit();
        return git.ExitCode switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidOperationException($"Could not compare {tag} with HEAD (git exited with {git.ExitCode}).")
        };
    }

    internal static void Verify(string package, string dependency, string version) =>
        Verify(package, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [dependency] = version }, exact: false);

    internal static void VerifyPins(string package, params string[] pairs)
    {
        if (pairs.Length % 2 != 0) throw new ArgumentException("Expected dependency ID and version pairs.");
        var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pairs.Length; i += 2)
        {
            var id = pairs[i];
            if (!id.StartsWith("M.Super.", StringComparison.OrdinalIgnoreCase) || Parse(pairs[i + 1]) == null)
                throw new ArgumentException($"Invalid sibling pin {id} {pairs[i + 1]}.");
            if (!pins.TryAdd(id, pairs[i + 1])) throw new ArgumentException($"Duplicate sibling pin {id}.");
        }
        Verify(package, pins, exact: true);
    }

    private static void Verify(string package, Dictionary<string, string> pins, bool exact)
    {
        using var archive = ZipFile.OpenRead(package);
        var spec = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        using var stream = spec.Open();
        var root = XElement.Load(stream);
        var ns = root.Name.Namespace;
        var metadata = root.Elements(ns + "metadata").Single();
        var dependencies = metadata.Elements(ns + "dependencies").SingleOrDefault() ?? new XElement(ns + "dependencies");

        // NuGet supports either a flat dependency list or one list per target framework.
        var groups = dependencies.Elements(ns + "group").ToArray();
        if (groups.Length > 0 && dependencies.Elements(ns + "dependency").Any())
            throw new InvalidDataException($"Mixed flat and grouped dependencies in {spec.FullName}.");
        foreach (var group in groups.DefaultIfEmpty(dependencies))
        {
            var location = $"{spec.FullName} ({(string?)group.Attribute("targetFramework") ?? "all frameworks"})";
            var remaining = new Dictionary<string, string>(pins, pins.Comparer);
            foreach (var dependency in group.Elements(ns + "dependency"))
            {
                var id = (string?)dependency.Attribute("id") ?? throw new InvalidDataException($"Missing dependency ID in {location}.");
                if (!pins.ContainsKey(id) && !(exact && id.StartsWith("M.Super.", StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!remaining.Remove(id, out var version))
                    throw new InvalidDataException($"Unexpected or duplicate dependency {id} in {location}.");
                if ((string?)dependency.Attribute("version") != version)
                    throw new InvalidDataException($"Expected {id} dependency with version {version} in {location}.");
            }
            if (remaining.Count > 0)
                throw new InvalidDataException($"Missing {string.Join(", ", remaining.Keys)} in {location}.");
        }
    }
}
