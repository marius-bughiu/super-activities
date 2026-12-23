using System.Xml.Linq;

namespace Super.Cli.Sbom;

// A process archive has one execution target. Its own nuspec can pin
// different versions or include additional packages at publish time.
internal sealed class PackageTargets
{
    private readonly string[] _libraries;
    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _groups = new(StringComparer.Ordinal);

    internal PackageTargets(XElement metadata, IEnumerable<string> libraries)
    {
        _libraries = libraries.Select(NormalizeFramework).Distinct().ToArray();
        XNamespace ns = metadata.Name.Namespace;
        var section = metadata.Elements(ns + "dependencies").SingleOrDefault();
        if (section == null) return;
        if (section.Elements(ns + "group").Any())
        {
            foreach (var group in section.Elements())
            {
                if (group.Name != ns + "group") throw new InvalidDataException();
                string framework = ((string?)group.Attribute("targetFramework"))?.Trim() ?? "";
                _groups.Add(NormalizeFramework(framework), References(group));
            }
        }
        else _groups.Add("", References(section));

        IReadOnlyDictionary<string, string> References(XElement parent)
        {
            var packages = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dependency in parent.Elements())
            {
                if (dependency.Name != ns + "dependency") throw new InvalidDataException();
                Automation.AddPackage(packages, (string?)dependency.Attribute("id"), (string?)dependency.Attribute("version"));
            }
            return packages;
        }
    }

    internal string? Framework(string platform, string? declared)
    {
        // UiPath sometimes omits dotNetVersion. Prefer the process DLL target
        // over a list of alternative groups. Never guess between runtime versions.
        var groups = _groups.Keys.Where(f => f != "").ToArray();
        string? target = platform == "Legacy" ? "net461" : declared;
        target ??= (_libraries.Length != 0 ? _libraries : groups)
            .Select(f => f.Split('-')[0]).Distinct().SingleOrDefault();
        if (target == null) return null;
        var libraries = _libraries.Where(f => f.Split('-')[0] == target).ToArray();
        if (_libraries.Length != 0 && libraries.Length == 0) throw new InvalidDataException();

        // The compiled process identifies its platform even when the nuspec
        // offers alternative groups. Only infer it from the groups when lib/
        // omits the qualifier (for example net8.0 vs net8.0-windows7.0).
        var qualified = libraries.Where(f => f.Contains('-')).SingleOrDefault();
        if (qualified != null) return qualified;
        if (platform != "Windows") return target;
        return groups.Where(f => f.StartsWith(target + "-windows", StringComparison.Ordinal))
            .SingleOrDefault() ?? target;
    }

    internal IReadOnlyDictionary<string, string>? Dependencies(string target)
    {
        if (_groups.Count == 0) return null; // No dependency declaration. Fall back to the embedded project.
        if (_groups.TryGetValue(target, out var exact)) return exact;
        if (_groups.TryGetValue(target.Split('-')[0], out var neutral)) return neutral;
        if (_groups.TryGetValue("", out var fallback)) return fallback;
        throw new InvalidDataException("No matching process dependency group.");
    }

    private static string NormalizeFramework(string hint)
    {
        // NuGet can write the long name in the nuspec and the short TFM in lib/.
        // Preserve any OS qualifier so platform and version conflicts still surface.
        var parts = hint.ToLowerInvariant().Split('-', 2);
        var framework = parts[0].Replace(", ", ",", StringComparison.Ordinal) switch
        {
            ".netframework4.6.1" or ".netframework,version=v4.6.1" => "net461",
            ".netcoreapp6.0" or ".netcoreapp,version=v6.0" => "net6.0",
            ".netcoreapp8.0" or ".netcoreapp,version=v8.0" => "net8.0",
            ".netcoreapp10.0" or ".netcoreapp,version=v10.0" => "net10.0",
            _ => parts[0]
        };
        if (parts.Length == 1) return framework;
        if (!parts[1].StartsWith("windows", StringComparison.Ordinal)) return framework + "-" + parts[1];

        // The SDK expands the implicit Windows platform version to 7.0 for
        // .NET 6, 8 and 10. Normalize both nuspec and lib/ spellings before
        // looking up a group or checking for duplicate target definitions.
        string version = parts[1]["windows".Length..];
        if (version.Length == 0) version = "7.0";
        if (!version.Contains('.')) version += ".0";
        if (version.Any(c => c != '.' && !char.IsAsciiDigit(c)) || !Version.TryParse(version, out var platform))
            throw new InvalidDataException();
        return framework + "-windows" + (platform.Build <= 0 && platform.Revision <= 0
            ? platform.ToString(2)
            : new Version(platform.Major, platform.Minor, platform.Build, Math.Max(0, platform.Revision)).ToString());
    }
}
