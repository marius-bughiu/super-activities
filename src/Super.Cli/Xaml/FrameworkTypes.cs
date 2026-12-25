using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace Super.Cli.Xaml;

/// <summary>
/// The types of .NET by the names of their assemblies. Many types moved to another one, and .NET still leads from the old name to
/// the type. Windows - Legacy, Windows and cross-platform projects therefore use different names, such as System.Data and
/// System.Data.Common for DataTable.
/// </summary>
internal static class FrameworkTypes
{
    // Only the names are read, and only from the folder of the running .NET. A workflow cannot choose another file.
    private static readonly Lazy<Dictionary<string, Lazy<HashSet<string>>>> Assemblies = new(() =>
        Directory.GetFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll").ToDictionary(file => Path.GetFileNameWithoutExtension(file),
            file => new Lazy<HashSet<string>>(() => Read(file)), StringComparer.OrdinalIgnoreCase));

    /// <summary>Whether the assembly belongs to .NET and has the type or leads to it.</summary>
    /// <param name="name">Without the number of type arguments. A class inside another one follows a plus sign.</param>
    internal static bool Contains(string assembly, string ns, string name) =>
        Assemblies.Value.TryGetValue(assembly, out var types) && types.Value.Contains($"{ns}.{name.Split('+')[0]}");

    private static HashSet<string> Read(string path)
    {
        using var file = new PEReader(File.OpenRead(path));
        if (!file.HasMetadata) return [];
        var metadata = file.GetMetadataReader();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in metadata.TypeDefinitions.Select(metadata.GetTypeDefinition))
            if ((type.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public) Add(type.Namespace, type.Name);
        foreach (var type in metadata.ExportedTypes.Select(metadata.GetExportedType))
            if (type.IsForwarder) Add(type.Namespace, type.Name);
        return names;

        void Add(StringHandle ns, StringHandle name) => names.Add($"{metadata.GetString(ns)}.{metadata.GetString(name).Split('`')[0]}");
    }
}
