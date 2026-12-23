using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Super.Shared.ManifestEntries;

namespace Super.Cli.Sbom;

internal sealed record Automation(string Name, string Version, string Framework, string Runtime,
    IReadOnlyDictionary<string, string> Packages, string? Archive)
{
    internal static Automation Load(string input, string? runtime)
    {
        if (Directory.Exists(input)) input = Path.Combine(input, "project.json");
        bool packed = input.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase);
        if (!packed && !Path.GetFileName(input).Equals("project.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a UiPath project directory, project.json or process package.");

        return packed ? PackageArchive.ReadProject(input, runtime) : Parse(SourceFile.Read(input).Text, runtime);
    }

    internal static Automation Parse(string text, string? runtime, string? hint = null, string? archive = null,
        PackageTargets? targets = null)
    {
        using var manifest = JsonDocument.Parse(text, Super.Shared.ManifestEntries.Options with { AllowDuplicateProperties = false });
        var root = manifest.RootElement;
        string? name = Text(root, "name");
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            throw new InvalidDataException("Expected a project name.");
        string version = Text(root, "projectVersion") ?? "";
        if (version.Length > 1024 || version.Any(char.IsControl))
            throw new InvalidDataException("Invalid project version.");
        var platform = Text(root, "targetFramework");
        if (platform is not ("Windows" or "Portable" or "Legacy"))
            throw new InvalidDataException("Expected a Windows, Portable or Legacy UiPath project.");

        // UiPath CLI 1.208 omits dotNetVersion in .NET 8 process archives.
        var declared = Property(root, "dotNetVersion");
        hint ??= targets?.Framework(platform, Text(root, "dotNetVersion"));
        var target = declared.ValueKind == JsonValueKind.Undefined ? hint?.Split('-')[0] ?? "net8.0" : Text(root, "dotNetVersion");
        if (platform == "Legacy") target = "net461";
        else if (target is not ("net6.0" or "net8.0" or "net10.0"))
            throw new InvalidDataException("Unsupported UiPath .NET version.");
        if (hint != null && !string.Equals(hint.Split('-')[0], target, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The package target and project runtime disagree.");
        bool windows = platform != "Portable";
        if (hint?.Contains('-') == true)
        {
            if (platform != "Windows" || !Matches(hint, @"net(?:6|8|10)\.0-windows(?:[0-9]+(?:\.[0-9]+){0,3})?"))
                throw new InvalidDataException("The package OS target and project platform disagree.");
            target = hint;
        }
        else if (platform == "Windows") target += "-windows";
        runtime ??= windows && !OperatingSystem.IsWindows() ? "win-x64" : RuntimeInformation.RuntimeIdentifier;
        if (!Matches(runtime, @"[a-z0-9][a-z0-9.-]{0,62}-[a-z0-9]+") ||
            windows && !runtime.StartsWith("win", StringComparison.Ordinal))
            throw new InvalidDataException("Use a portable runtime identifier compatible with the project platform.");

        if (targets?.Dependencies(target) is { } packed)
            return new(name, version, target, runtime, packed, archive);

        var dependencies = Property(root, "dependencies");
        var packages = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (dependencies.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Expected a dependencies object in project.json.");
        foreach (var item in dependencies.EnumerateObject())
        {
            AddPackage(packages, item.Name, item.Value.ValueKind == JsonValueKind.String ? item.Value.GetString() : null);
        }
        return new(name, version, target, runtime, packages, archive);
    }

    internal static void AddPackage(IDictionary<string, string> packages, string? name, string? range)
    {
        // NuGet interprets strict pins and ranges. Apply the same checks to both
        // manifest formats before writing any package reference into MSBuild.
        if (name == null || !PackageId(name) || range is not { Length: > 0 and <= 256 } ||
            !Matches(range, @"[a-zA-Z0-9.*+, ()\[\]-]+") || !range.Any(char.IsAsciiDigit) && range != "*" ||
            !packages.TryAdd(name, range))
            throw new InvalidDataException("Invalid package ID, version range or duplicate dependency.");
    }

    internal static bool PackageId(string name) =>
        name.Length is > 0 and <= 100 && Matches(name, @"[a-zA-Z0-9_][a-zA-Z0-9_.-]*");

    private static bool Matches(string value, string pattern) =>
        Regex.IsMatch(value, @"\A" + pattern + @"\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
}
