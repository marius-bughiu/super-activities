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
            found |= (metadata.GetString(type.Namespace), metadata.GetString(type.Name), metadata.GetString(member.Name)) switch
            {
                ("System.Diagnostics", "Process", "Start") or
                ("Microsoft.VisualBasic", "Interaction", "Shell") => Capabilities.ProcessStart,
                ("System.Reflection", "Assembly", "Load" or "LoadFrom" or "LoadFile" or "LoadModule" or "LoadWithPartialName" or "UnsafeLoadFrom"
                    or "ReflectionOnlyLoad" or "ReflectionOnlyLoadFrom") or
                ("System.Runtime.Loader", "AssemblyLoadContext", "LoadFromAssemblyName" or "LoadFromAssemblyPath" or "LoadFromStream"
                    or "LoadFromNativeImagePath") or
                ("System", "AppDomain", "Load" or "ExecuteAssembly" or "ExecuteAssemblyByName" or "CreateInstance" or "CreateInstanceAndUnwrap"
                    or "CreateInstanceFrom" or "CreateInstanceFromAndUnwrap") or
                ("System", "Activator", "CreateInstanceFrom" or "CreateComInstanceFrom") => Capabilities.DynamicLoading,
                ("System", "Activator", "CreateInstance") when ReturnsHandle(metadata, member) => Capabilities.DynamicLoading,
                ("System.Runtime.InteropServices", "NativeLibrary", "Load" or "TryLoad") or
                ("System.Runtime.Loader", "AssemblyLoadContext", "LoadUnmanagedDllFromPath") => Capabilities.PInvoke,
                _ => Capabilities.None
            };
        }
        return found;
    }

    // Activator.CreateInstance takes a type, or the names of an assembly and a type. Only the second form returns an ObjectHandle.
    private static bool ReturnsHandle(MetadataReader metadata, MemberReference member)
    {
        var signature = metadata.GetBlobReader(member.Signature);
        if (signature.ReadSignatureHeader().IsGeneric) return false;
        signature.ReadCompressedInteger();
        return signature.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle;
    }
}
