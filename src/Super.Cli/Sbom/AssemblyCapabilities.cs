using System.Reflection;
using System.Reflection.Metadata;

namespace Super.Cli.Sbom;

[Flags]
internal enum Capabilities
{
    None = 0,
    PInvoke = 1,
    ProcessStart = 2,
    DynamicLoading = 4,
    /// <summary>The whole file is native code, so nothing else is known about it.</summary>
    Native = 8,
    Unreadable = 16
}

// Reads the method table and the references of an assembly. An assembly that is loaded could run
// its own code, so nothing here ever loads one. A reference shows what the code can call, not that it does.
internal static class AssemblyCapabilities
{
    internal static Capabilities Read(MetadataReader metadata)
    {
        var found = Capabilities.None;
        foreach (var handle in metadata.MethodDefinitions)
            if ((metadata.GetMethodDefinition(handle).Attributes & MethodAttributes.PinvokeImpl) != 0)
            {
                found |= Capabilities.PInvoke;
                break;
            }
        foreach (var handle in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(handle);
            if (member.Parent.Kind != HandleKind.TypeReference) continue;
            var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
            found |= Known(metadata.GetString(type.Namespace), metadata.GetString(type.Name), metadata.GetString(member.Name));
        }
        return found;
    }

    private static Capabilities Known(string space, string type, string member) => (space, type, member) switch
    {
        ("System.Diagnostics", "Process", "Start") => Capabilities.ProcessStart,
        ("System.Reflection", "Assembly", "Load" or "LoadFrom" or "LoadFile" or "LoadWithPartialName" or "UnsafeLoadFrom") or
        ("System.Runtime.Loader", "AssemblyLoadContext", "LoadFromAssemblyName" or "LoadFromAssemblyPath" or "LoadFromStream"
            or "LoadFromNativeImagePath") or
        ("System", "AppDomain", "Load" or "ExecuteAssembly" or "ExecuteAssemblyByName" or "CreateInstanceFrom"
            or "CreateInstanceFromAndUnwrap") or
        ("System", "Activator", "CreateInstanceFrom") => Capabilities.DynamicLoading,
        ("System.Runtime.InteropServices", "NativeLibrary", "Load" or "TryLoad") => Capabilities.PInvoke,
        _ => Capabilities.None
    };
}
