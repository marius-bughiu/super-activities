using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Confluent.Kafka;
using Super.Messaging.Activities;

namespace Super.Messaging.Kafka.Activities;

/// <summary>
/// Finds librdkafka in the NuGet package folder when the host does not. A workflow host loads activity
/// assemblies from that folder without the metadata that tells .NET where the native files are.
/// </summary>
internal static class KafkaNative
{
    private const string Package = "librdkafka.redist";
    private static readonly object Gate = new();
    private static bool _attached;

    /// <summary>Runs the client's own loader with this search as a fallback.</summary>
    internal static void EnsureLoaded(Func<bool> load)
    {
        var client = typeof(Library).Assembly;
        lock (Gate)
        {
            // .NET raises this event only after its own search has failed.
            if (!_attached) AssemblyLoadContext.GetLoadContext(client)!.ResolvingUnmanagedDll += (_, name) => Resolve(name);
            _attached = true;
        }
        try { load(); }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
        {
            throw new BrokerException($"Kafka needs the native library librdkafka, which could not be loaded. Restore " +
                $"the package {Package} and check that it contains runtimes/{Rid}/native. There is no build for Windows on ARM.", Rid);
        }
    }

    private static string Rid => (OperatingSystem.IsWindows() ? "win-" : OperatingSystem.IsMacOS() ? "osx-" : "linux-") +
        RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    // The client asks for librdkafka and, on Linux, for a variant when the first one cannot be loaded.
    private static IntPtr Resolve(string name)
    {
        if (!name.EndsWith("librdkafka", StringComparison.Ordinal)) return IntPtr.Zero;
        var file = name + (OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so");
        // Windows finds OpenSSL and the other libraries next to a file that is loaded by its full path.
        foreach (var folder in Folders(typeof(Library).Assembly))
            if (NativeLibrary.TryLoad(Path.Combine(folder, "runtimes", Rid, "native", file), out var handle)) return handle;
        return IntPtr.Zero;
    }

    private static IEnumerable<string> Folders(System.Reflection.Assembly client)
    {
        var roots = new[]
        {
            // The client is in <root>/confluent.kafka/<version>/lib/<framework>.
            Path.Combine(client.Location, "..", "..", "..", "..", ".."),
            Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? "",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages")
        };
        var needed = client.GetName().Version!;
        // Never search relative to the current directory. A stranger's file could be there.
        foreach (var root in roots.Where(Path.IsPathFullyQualified)
            .Select(root => Path.GetFullPath(Path.Combine(root, Package))).Where(Directory.Exists))
            // NuGet picks the lowest version that the client accepts. Prefer the same one.
            foreach (var (_, folder) in Directory.GetDirectories(root)
                .Select(folder => (Version: Version.TryParse(Path.GetFileName(folder), out var version) ? version : null, folder))
                .Where(item => item.Version != null && item.Version >= new Version(needed.Major, needed.Minor, needed.Build))
                .OrderBy(item => item.Version))
                yield return folder;
    }
}
