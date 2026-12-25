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
        var needed = (home == null ? null : Dependency(Path.Combine(home.FullName, name.ToLowerInvariant() + ".nuspec"), package))
            ?? new Version(client.Version!.Major, client.Version.Minor, Math.Max(0, client.Version.Build));
        var roots = new[]
        {
            home?.Parent?.Parent?.FullName ?? "",
            Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? "",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages")
        };
        // Never search relative to the current directory. A stranger's file could be there.
        return roots.Where(Path.IsPathFullyQualified).Select(root => Path.GetFullPath(Path.Combine(root, package.ToLowerInvariant())))
            .Distinct().Where(Directory.Exists).SelectMany(root => Directory.GetDirectories(root)
                .Select(item => (Version: Version.TryParse(Path.GetFileName(item), out var found) ? found : null, Path: item))
                // NuGet picks the lowest version that the client accepts. Prefer the same one.
                .Where(item => item.Version != null && item.Version >= needed).OrderBy(item => item.Version))
            .Select(item => Path.Combine(item.Path, "runtimes", Rid, "native", file));
    }

    /// <summary>The lowest version of a package that another package accepts.</summary>
    private static Version? Dependency(string nuspec, string package)
    {
        if (!File.Exists(nuspec)) return null;
        try
        {
            using var file = File.OpenRead(nuspec);
            using var reader = XmlReader.Create(file);
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "dependency"
                    && package.Equals(reader.GetAttribute("id"), StringComparison.OrdinalIgnoreCase)
                    && Version.TryParse(reader.GetAttribute("version")?.Trim('[', '(', ' ').Split(',', ']', '-')[0], out var version)) return version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException) { }
        return null;
    }
}
