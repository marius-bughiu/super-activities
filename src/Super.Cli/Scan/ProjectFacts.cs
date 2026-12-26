using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Cli.Sbom;
using static Super.Shared.ManifestEntries;

namespace Super.Cli.Scan;

/// <summary>What project.json says, and for a package also its layout. docs/scan.md has the source of each rule.</summary>
internal static partial class ProjectFacts
{
    internal const string Legacy = "windows-legacy", Windows = "windows", CrossPlatform = "cross-platform";

    // https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-automation-projects#setting-the-minimum-robot-version
    private static readonly Dictionary<string, string> Robots = new(StringComparer.Ordinal)
    {
        ["net6.0"] = "22.4", ["net8.0"] = "24.10", ["net10.0"] = "26.10"
    };

    /// <summary>Other tools have files with this name too, such as Nx and early versions of .NET Core.</summary>
    internal static bool IsUiPath(string text)
    {
        using var document = JsonDocument.Parse(text, Super.Shared.ManifestEntries.Options);
        return new[] { "studioVersion", "schemaVersion", "expressionLanguage", "designOptions", "targetFramework", "entryPoints" }
            .Any(name => Property(document.RootElement, name).ValueKind != JsonValueKind.Undefined);
    }

    // legacyLayout: The archive has the project where only a Windows - Legacy package has it
    internal static void Read(ProcessReport report, string text, PackageTargets? targets, bool legacyLayout)
    {
        using var document = JsonDocument.Parse(text, Super.Shared.ManifestEntries.Options with { AllowDuplicateProperties = false });
        var root = document.RootElement;
        report.Name = Fact.Of(Text(root, "name"));
        report.Version = Fact.Of(Text(root, "projectVersion"));
        report.Studio = Fact.Of(Text(root, "studioVersion"));
        report.Language = Fact.Of(Text(root, "expressionLanguage"));
        report.Type = Fact.Of(Text(Property(root, "designOptions"), "outputType"));
        report.Compatibility = Compatibility(Text(root, "targetFramework"), Text(root, "studioVersion"), legacyLayout);
        report.DotNet = DotNet(root, report.Compatibility, targets);
        report.MinimumRobot = report.Compatibility.Value == Legacy ? Fact.Absent<string>()
            : report.DotNet.Value is { } framework ? Robots.TryGetValue(framework, out string? robot) ? robot : Fact.Unknown<string>(framework)
            : Fact.Unknown<string>(report.DotNet.Raw);
        report.Dependencies = Dependencies(report, root, targets);
    }

    private static Fact<string> Compatibility(string? target, string? studio, bool legacyLayout) => target switch
    {
        "Legacy" => Legacy,
        "Windows" => Windows,
        "Portable" => CrossPlatform,
        // Studio 21.10 brought the other two. Before that every project was Windows - Legacy, and early versions wrote no value.
        null when legacyLayout || Number().Match(studio ?? "") is { Success: true } match
            && new Version(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value)) < new Version(21, 10) => Legacy,
        null => Fact.Unknown<string>(),
        _ => Fact.Unknown<string>(ScanText.Clean(target))
    };

    private static Fact<string> DotNet(JsonElement root, Fact<string> compatibility, PackageTargets? targets)
    {
        if (compatibility.Value == Legacy) return "net461";
        string? declared = Text(root, "dotNetVersion");
        if (declared != null && !Framework().IsMatch(declared)) return Fact.Unknown<string>(ScanText.Clean(declared));
        if (targets != null && compatibility.Value is { } platform)
        {
            try
            {
                if (targets.Framework(platform == Windows ? "Windows" : "Portable", declared)?.Split('-')[0] is { } framework)
                    return Framework().IsMatch(framework) ? framework : Fact.Unknown<string>(ScanText.Clean(framework));
            }
            // The DLL of the process is for another version than the project names.
            catch (InvalidDataException) when (declared != null) { return Fact.Unknown<string>(declared); }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { } // Several targets that contradict each other.
        }
        if (declared != null) return declared;
        // UiPath does not document this property, so it is a hint and no value.
        return Fact.Unknown<string>(Text(Property(root, "runtimeOptions"), "robotVersion") is { } robot
            ? "runtimeOptions.robotVersion " + ScanText.Clean(robot) : null);
    }

    private static Fact<IReadOnlyList<PackageReference>> Dependencies(ProcessReport report, JsonElement root, PackageTargets? targets)
    {
        IReadOnlyDictionary<string, string>? packages = null;
        try
        {
            // Publishing can change the versions, so the package counts more than the project inside.
            if (targets != null && report.DotNet.Value is { } framework)
            {
                string? target = framework == "net461" ? framework : targets.Framework(report.Compatibility.Value == Windows ? "Windows" : "Portable", framework);
                packages = targets.Dependencies(target!);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { }
        if (packages == null)
        {
            var section = Property(root, "dependencies");
            if (section.ValueKind == JsonValueKind.Undefined) return Fact.Absent<IReadOnlyList<PackageReference>>();
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var package in section.EnumerateObject())
                    Automation.AddPackage(found, package.Name, package.Value.ValueKind == JsonValueKind.String ? package.Value.GetString() : null);
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
            {
                report.Problems.Add(new(ProcessFiles.Manifest, "The dependencies cannot be read."));
                return Fact.Unknown<IReadOnlyList<PackageReference>>();
            }
            packages = found;
        }
        // A list with one exact version in brackets is how Studio writes an exact version.
        return packages.Select(package => new PackageReference(ScanText.Clean(package.Key), ScanText.Clean(Exact(package.Value))))
            .OrderBy(package => package.Id, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string Exact(string range) => range is ['[', .. var version, ']'] && !version.Contains(',') ? version : range;

    [GeneratedRegex(@"\A(\d{1,4})\.(\d{1,4})(?:\.|\z)", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    [GeneratedRegex(@"\Anet[1-9][0-9]?\.[0-9]\z", RegexOptions.CultureInvariant)]
    private static partial Regex Framework();
}
