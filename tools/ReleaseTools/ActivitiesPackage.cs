using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using NuGet.Versioning;

namespace ReleaseTools;

internal static class ActivitiesPackage
{
    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;

    internal static void Verify(string package, bool publish)
    {
        using var archive = ZipFile.OpenRead(package);
        var spec = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", IgnoreCase));
        using var stream = spec.Open();
        var root = XElement.Load(stream);
        var ns = root.Name.Namespace;
        var metadata = root.Element(ns + "metadata");
        if ((string?)metadata?.Element(ns + "id") != "M.Super.Activities")
            throw new InvalidDataException("Expected M.Super.Activities.");
        if (publish && (!NuGetVersion.TryParse((string?)metadata.Element(ns + "version"), out var version) ||
                        version.Major < 2))
            throw new InvalidDataException("Removing Write Message requires M.Super.Activities 2.0.0 or later.");
        foreach (var dependency in metadata.Descendants(ns + "dependency"))
            CheckReference(dependency.Attribute("id")?.Value ?? throw new InvalidDataException("Missing dependency ID."));

        if (archive.Entries.Any(e => e.Name.Equals("Super.TestFixtures.dll", IgnoreCase)))
            throw new InvalidDataException("The test fixture assembly cannot ship with activities.");
        var assemblies = archive.Entries.Where(e => e.Name.Equals("Super.Activities.dll", IgnoreCase)).ToArray();
        if (!assemblies.Any(e => e.FullName.StartsWith("lib/", IgnoreCase)))
            throw new InvalidDataException("Missing Super.Activities.dll under lib/.");
        foreach (var assembly in assemblies) VerifyAssembly(assembly, publish);
    }

    // Read definitions without loading the assembly or requiring Studio on the build agent.
    private static void VerifyAssembly(ZipArchiveEntry assembly, bool publish)
    {
        using var input = assembly.Open();
        using var image = new MemoryStream();
        input.CopyTo(image);
        image.Position = 0;
        using var pe = new PEReader(image);
        var reader = pe.GetMetadataReader();
        if (reader.GetString(reader.GetAssemblyDefinition().Name) != "Super.Activities")
            throw new InvalidDataException($"Unexpected assembly identity in {assembly.FullName}.");
        foreach (var handle in reader.AssemblyReferences)
            CheckReference(reader.GetString(reader.GetAssemblyReference(handle).Name));
        var hasActivity = false;
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            var name = reader.GetString(type.Name);
            if (name is "WriteMessage" or "WriteMessageViewModel")
                throw new InvalidDataException($"{assembly.FullName} contains the retired {name} sample.");
            const TypeAttributes mask = TypeAttributes.VisibilityMask | TypeAttributes.Abstract;
            if (publish && (type.Attributes & mask) == TypeAttributes.Public)
                hasActivity |= IsActivity(reader, type.BaseType);
        }
        if (publish && !hasActivity)
            throw new InvalidDataException($"{assembly.FullName} has no public activities to publish.");
    }

    private static bool IsActivity(MetadataReader reader, EntityHandle parent)
    {
        // Follow local base classes and unwrap constructed generic bases such as CodeActivity<T>.
        for (var depth = 0; depth < reader.TypeDefinitions.Count && !parent.IsNil; depth++)
        {
            if (parent.Kind == HandleKind.TypeSpecification)
            {
                var spec = reader.GetTypeSpecification((TypeSpecificationHandle)parent);
                var signature = reader.GetBlobReader(spec.Signature);
                if (signature.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance ||
                    signature.ReadSignatureTypeCode() != SignatureTypeCode.TypeHandle) return false;
                parent = signature.ReadTypeHandle();
            }
            if (parent.Kind == HandleKind.TypeReference)
            {
                var type = reader.GetTypeReference((TypeReferenceHandle)parent);
                if (type.ResolutionScope.Kind != HandleKind.AssemblyReference) return false;
                var assembly = reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope);
                return reader.GetString(assembly.Name) == "System.Activities" &&
                       reader.GetString(type.Namespace) == "System.Activities" &&
                       reader.GetString(type.Name).Split('`')[0] is
                           "Activity" or "NativeActivity" or "CodeActivity" or "AsyncCodeActivity";
            }
            if (parent.Kind != HandleKind.TypeDefinition) return false;
            parent = reader.GetTypeDefinition((TypeDefinitionHandle)parent).BaseType;
        }
        return false;
    }

    private static void CheckReference(string name)
    {
        if (name.StartsWith("M.Super.", IgnoreCase) || name.StartsWith("Super.", IgnoreCase))
            throw new InvalidDataException($"Standalone activities cannot depend on {name}.");
    }
}
