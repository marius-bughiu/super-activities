global using Guard = Super.Extensions.ExceptionGuard;
using System.Reflection;
using Super.Extensions;

namespace Super.Audit.Activities;

internal sealed record LoadedAssembly(string Name, string Version, string PublicKeyToken, string Sha256)
{
    internal static LoadedAssembly? Read(Assembly assembly)
    {
        try
        {
            if (assembly.IsDynamic) return null;
            var name = assembly.GetName();
            if (string.IsNullOrEmpty(name.Name)) return null;
            return new(name.Name, name.Version?.ToString() ?? "",
                Convert.ToHexString(name.GetPublicKeyToken() ?? []).ToLowerInvariant(),
                AssemblyDigest.Read(assembly)?.ToLowerInvariant() ?? "");
        }
        catch (Exception ex) when (!Guard.IsFatal(ex)) { return null; }
    }
}
