using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Xml;

namespace Super.Shared;

/// <summary>
/// Finds the native files of a NuGet package when the host does not. A workflow host loads activity assemblies from the
/// package folder without the metadata that tells .NET where the native files are.
/// </summary>
internal static class NativePackage
{
    private static readonly HashSet<Assembly> Attached = new();

    internal static string Rid => (OperatingSystem.IsWindows() ? "win-" : OperatingSystem.IsMacOS() ? "osx-" : "linux-") +
        RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    /// <summary>Whether .NET could not load a native library. It can also report that as the failure of a type.</summary>
    internal static bool IsMissing(Exception ex) => ex.GetBaseException() is DllNotFoundException or BadImageFormatException;

    /// <summary>Adds the search for a client and the package with its native files.</summary>
    /// <param name="client">An assembly from the package with the same name. Only its first call counts.</param>
    /// <param name="package">The package with the native files.</param>
    /// <param name="file">The file for a library that the client asks for, or null if the library is not from this package.</param>
    internal static void Attach(Assembly client, string package, Func<string, string?> file)
    {
        // Nobody may use the client before the search is there. Some clients try to load their library only once.
        lock (Attached)
        {
            if (!Attached.Add(client)) return;
            // .NET raises this event only after its own search has failed.
            AssemblyLoadContext.GetLoadContext(client)!.ResolvingUnmanagedDll += (_, name) =>
            {
                if (file(name) is { } found)
                    // Windows finds other libraries next to a file that is loaded by its full path.
                    foreach (string path in Files(client.Location, client.GetName(), package, found))
                        if (NativeLibrary.TryLoad(path, out var handle)) return handle;
                return IntPtr.Zero;
            };
        }
    }

    /// <summary>The possible places of a native file. The best one comes first.</summary>
    internal static IEnumerable<string> Files(string location, AssemblyName client, string package, string file)
    {
        // The client is somewhere below <root>/<name>/<version>, such as in lib/net8.0 or in runtimes/win/lib/net8.0.
        string name = client.Name!;
        var home = location.Length == 0 ? null : new FileInfo(location).Directory;
        while (home != null && !name.Equals(home.Parent?.Name, StringComparison.OrdinalIgnoreCase)) home = home.Parent;
        var accepted = home == null ? [] : Dependencies(Path.Combine(home.FullName, name.ToLowerInvariant() + ".nuspec"), package);
        // Without a useful answer it is the version of the client or a later one.
        if (accepted.Count == 0) accepted.Add(new(Number(client.Version!.ToString(3)), true, null, false));
        var roots = new[]
        {
            home?.Parent?.Parent?.FullName ?? "",
            Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? "",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages")
        };
        // Never search relative to the current directory. A stranger's file could be there.
        return roots.Where(Path.IsPathFullyQualified).Select(root => Path.GetFullPath(Path.Combine(root, package.ToLowerInvariant())))
            .Distinct().Where(Directory.Exists).SelectMany(root => Directory.GetDirectories(root)
                .Select(item => (Version: Number(Path.GetFileName(item)), Path: item))
                // NuGet picks the lowest version that the client accepts. Prefer the same one.
                .Where(item => item.Version != null && accepted.Any(range => range.Contains(item.Version))).OrderBy(item => item.Version))
            .Select(item => Path.Combine(item.Path, "runtimes", Rid, "native", file));
    }

    /// <summary>The versions of a package that another package accepts. Each target framework of the other one can have its own range.</summary>
    private static List<VersionRange> Dependencies(string nuspec, string package)
    {
        var ranges = new List<VersionRange>();
        if (!File.Exists(nuspec)) return ranges;
        try
        {
            using var file = File.OpenRead(nuspec);
            using var reader = XmlReader.Create(file);
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "dependency"
                    && package.Equals(reader.GetAttribute("id"), StringComparison.OrdinalIgnoreCase)
                    && VersionRange.Read(reader.GetAttribute("version")) is { } range) ranges.Add(range);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException) { }
        return ranges;
    }

    /// <summary>The version of a release, always with four numbers. The folder of a preview has none here.</summary>
    private static Version? Number(string text) => Version.TryParse(text.Contains('.') ? text : text + ".0", out var found)
        ? new(found.Major, found.Minor, Math.Max(0, found.Build), Math.Max(0, found.Revision)) : null;

    /// <summary>Releases between two versions. An end that is null is open.</summary>
    private sealed record VersionRange(Version? Low, bool WithLow, Version? High, bool WithHigh)
    {
        internal bool Contains(Version version) =>
            (Low == null || (WithLow ? version >= Low : version > Low)) && (High == null || (WithHigh ? version <= High : version < High));

        // https://learn.microsoft.com/nuget/concepts/package-versioning#version-ranges
        internal static VersionRange? Read(string? range)
        {
            string text = range?.Trim() ?? "";
            if (text.Length == 0) return null;
            // A version without brackets is the lowest one. "[1.0]" is the only one.
            bool simple = text[0] is not ('[' or '(');
            if (!simple && (text.Length < 3 || text[^1] is not (']' or ')'))) return null;
            var ends = simple ? [text, ""] : text[1..^1].Split(',');
            if (ends.Length > 2 || !TryRead(ends[0], out var low, out bool lowPreview) || !TryRead(ends[^1], out var high, out bool highPreview)) return null;
            // A release comes after all previews of its number.
            return new(low, simple || lowPreview || text[0] == '[', high, text[^1] == ']' && !highPreview);
        }

        private static bool TryRead(string text, out Version? version, out bool preview)
        {
            text = text.Trim();
            string number = text.Split('-', '+')[0];
            preview = number.Length < text.Length && text[number.Length] == '-';
            version = text.Length == 0 ? null : Number(number);
            return text.Length == 0 || version != null;
        }
    }
}
