using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Microsoft.VisualBasic;
using Super.Cli.Sbom;
using Xunit;

namespace Super.Cli.Tests.Dependencies;

public sealed class CapabilityTests
{
    [Fact]
    public void EveryCallThatLoadsOrStartsSomethingIsRecognized()
    {
        (Capabilities Expected, MethodInfo Call)[] calls =
        [
            (Capabilities.DynamicLoading, Method(typeof(Assembly), "Load", typeof(byte[]))),
            (Capabilities.DynamicLoading, Method(typeof(Assembly), "Load", typeof(string))),
            (Capabilities.DynamicLoading, Method(typeof(Assembly), "LoadFile", typeof(string))),
            (Capabilities.DynamicLoading, Method(typeof(Assembly), "LoadModule", typeof(string), typeof(byte[]))),
            (Capabilities.DynamicLoading, Method(typeof(Assembly), "ReflectionOnlyLoad", typeof(byte[]))),
            (Capabilities.DynamicLoading, Method(typeof(AssemblyLoadContext), "LoadFromStream", typeof(Stream))),
            (Capabilities.DynamicLoading, Method(typeof(AppDomain), "Load", typeof(byte[]))),
            (Capabilities.DynamicLoading, Method(typeof(AppDomain), "CreateInstance", typeof(string), typeof(string))),
            (Capabilities.DynamicLoading, Method(typeof(AppDomain), "CreateInstanceAndUnwrap", typeof(string), typeof(string))),
            (Capabilities.DynamicLoading, Method(typeof(Activator), "CreateInstanceFrom", typeof(string), typeof(string))),
            // Two names load an assembly. A type is already there.
            (Capabilities.DynamicLoading, Method(typeof(Activator), "CreateInstance", typeof(string), typeof(string))),
            (Capabilities.DynamicLoading, Method(typeof(Activator), "CreateInstance", typeof(string), typeof(string), typeof(object[]))),
            (Capabilities.None, Method(typeof(Activator), "CreateInstance", typeof(Type))),
            (Capabilities.None, Method(typeof(Activator), "CreateInstance", typeof(Type), typeof(object[]))),
            (Capabilities.None, Method(typeof(Activator), "CreateInstance").MakeGenericMethod(typeof(object))),
            (Capabilities.None, Method(typeof(Type), "GetType", typeof(string))),
            (Capabilities.ProcessStart, Method(typeof(Process), "Start")),
            (Capabilities.ProcessStart, Method(typeof(Process), "Start", typeof(ProcessStartInfo))),
            (Capabilities.ProcessStart, Method(typeof(Interaction), "Shell", typeof(string), typeof(AppWinStyle), typeof(bool), typeof(int))),
            (Capabilities.PInvoke, Method(typeof(NativeLibrary), "Load", typeof(string))),
            (Capabilities.PInvoke, Method(typeof(AssemblyLoadContext), "LoadUnmanagedDllFromPath", typeof(string)))
        ];
        Assert.All(calls, call => Assert.Equal((call.Expected, call.Call), (Read(call.Call), call.Call)));
    }

    private static MethodInfo Method(Type type, string name, params Type[] parameters) =>
        type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance, parameters)
        ?? throw new MissingMethodException(type.Name, name);

    /// <summary>The capabilities of an assembly that refers only to this method.</summary>
    private static Capabilities Read(MethodInfo call)
    {
        var builder = new PersistedAssemblyBuilder(new AssemblyName("Sample"), typeof(object).Assembly);
        var type = builder.DefineDynamicModule("Sample").DefineType("Sample", TypeAttributes.Public);
        var code = type.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Static).GetILGenerator();
        code.Emit(OpCodes.Call, call);
        code.Emit(OpCodes.Ret);
        type.CreateType();
        using var stream = new MemoryStream();
        builder.Save(stream);
        stream.Position = 0;
        using var file = new PEReader(stream);
        return AssemblyCapabilities.Read(file.GetMetadataReader());
    }
}
